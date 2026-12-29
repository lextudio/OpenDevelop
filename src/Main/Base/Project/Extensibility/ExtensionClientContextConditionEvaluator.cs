using System;
using System.Linq;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Evaluates <see cref="ActivationConstraint.ClientContext"/> constraints, which the OpenDevelop.Extensibility build
	/// writes into an extension's manifest as
	/// <c>&lt;Condition name="ExtensionClientContext" key="Shell.ActiveEditorFileName" pattern="\.cs$"/&gt;</c>.
	/// The key's current value must match the pattern (case-insensitive); an unknown key never matches.
	/// </summary>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public sealed class ExtensionClientContextConditionEvaluator : IConditionEvaluator
#pragma warning restore OD0001
	{
		static readonly ConcurrentDictionary<string, Regex> patterns = new ConcurrentDictionary<string, Regex>(StringComparer.Ordinal);

		public bool IsValid(object parameter, Condition condition)
		{
			string key = condition.Properties["key"], pattern = condition.Properties["pattern"];
			if (key == ClientContextKey.Project.ItemPaths) // many values: any one matching is enough
				return MatchesAny(pattern, ProjectOf(parameter)?.Items.Select(i => i.FileName?.ToString()));
			if (key == ClientContextKey.Solution.ProjectCapabilities) // a value per project
				return MatchesAny(pattern, SD.ProjectService.CurrentSolution?.Projects.Select(CapabilitiesOf));
			if (key != null && key.StartsWith(ClientContextKey.Solution.ProjectBuildPropertyPrefix, StringComparison.Ordinal)) {
				string name = key.Substring(ClientContextKey.Solution.ProjectBuildPropertyPrefix.Length);
				return MatchesAny(pattern, SD.ProjectService.CurrentSolution?.Projects.Select(p => BuildPropertyOf(p, name)));
			}
			return Matches(key, pattern, k => GetValue(k, parameter));
		}

		/// <summary>
		/// The current value of a client context key, or null when the key is unknown. <paramref name="parameter"/> is the
		/// condition's caller: a project key reads that project (an <see cref="IProject"/>, or the project file a Solution Explorer node names),
		/// else the current project.
		/// </summary>
		static string GetValue(string key, object parameter)
		{
			switch (key) {
				case var _ when key == ClientContextKey.Shell.ActiveEditorFileName.Name:
					return SD.Workbench?.ActiveViewContent?.PrimaryFileName?.ToString() ?? string.Empty;
				case var _ when key == ClientContextKey.Shell.ActiveViewType.Name:
					// An extension's document editor is the view, whatever the IDE wraps it in.
					return ((SD.Workbench?.ActiveViewContent as ExtensionEditorView)?.EditorType ?? SD.Workbench?.ActiveViewContent?.GetType())?.FullName ?? string.Empty;
				case var _ when key == ClientContextKey.Shell.ActiveEditorContentType.Name: {
					// As the legacy TextContent condition reads it.
					var editor = SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>();
					return (editor != null ? SD.EditorControlService.GetLanguageId(editor.Document) : null) ?? string.Empty;
				}
				case var _ when key == ClientContextKey.Shell.TextEditorActive.Name:
					return Flag(SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>() != null);
				case var _ when key == ClientContextKey.Shell.SymbolKindAtCaret.Name:
					return ICSharpCode.SharpDevelop.Internal.ConditionEvaluators.SymbolTypeAtCaretConditionEvaluator.SymbolKindOf(parameter);
				case var _ when key == ClientContextKey.Shell.ActiveSelectionPath.Name:
					return SelectionPathOf(parameter);
				case var _ when key == ClientContextKey.Shell.ActiveSelectionFileName.Name: {
					string path = SelectionPathOf(parameter);
					return path.Length == 0 ? path : System.IO.Path.GetFileName(path);
				}
				case var _ when key == ClientContextKey.Shell.ActiveSelectionUri.Name: {
					string path = SelectionPathOf(parameter);
					return path.Length == 0 ? path : new Uri(path, UriKind.Absolute).AbsoluteUri;
				}
				case var _ when key == ClientContextKey.Shell.IsTextSelected.Name:
					return Flag(SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>()?.SelectionLength > 0);
				case var _ when key == ClientContextKey.Shell.OperatingSystem.Name:
					return OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
				case var _ when key == ClientContextKey.Shell.AbsentParts.Name:
					return string.Join(" ", ShellProduct.Current?.AbsentParts ?? Array.Empty<string>());
				case var _ when key == ClientContextKey.Debugger.IsDebugging.Name:
					return Flag(SD.Debugger.IsDebuggerLoaded && SD.Debugger.IsDebugging);
				case var _ when key == ClientContextKey.Debugger.IsProcessRunning.Name:
					return Flag(SD.Debugger.IsDebuggerLoaded && SD.Debugger.IsProcessRunning);
				case var _ when key == ClientContextKey.Debugger.BreakpointAtCaret.Name: {
					var editor = SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>();
					if (editor == null)
						return string.Empty;
					var onCaret = SD.BookmarkManager.Bookmarks
						.Where(b => b is ICSharpCode.SharpDevelop.Editor.Bookmarks.IBreakpointBookmark && b.FileName == editor.FileName && b.LineNumber == editor.Caret.Line)
						.Cast<ICSharpCode.SharpDevelop.Editor.Bookmarks.IBreakpointBookmark>().ToArray();
					return onCaret.Length == 0 ? string.Empty : onCaret.Any(b => b.IsEnabled) ? "enabled" : "disabled";
				}
				case var _ when key == ClientContextKey.Project.TargetFrameworks.Name:
					return TargetFrameworksOf(ProjectOf(parameter));
				case var _ when key == ClientContextKey.Solution.StartupProjectTargetFrameworks.Name:
					return TargetFrameworksOf(SD.ProjectService.CurrentSolution?.StartupProject);
				case var _ when key == ClientContextKey.Project.Sdks.Name:
					return ProjectFileFacts.Read(ProjectOf(parameter)?.FileName?.ToString()).Sdks;
				case var _ when key == ClientContextKey.Project.PackageReferences.Name:
					return ProjectFileFacts.Read(ProjectOf(parameter)?.FileName?.ToString()).PackageReferences;
				case var _ when key == ClientContextKey.Project.Capabilities.Name:
					return CapabilitiesOf(ProjectOf(parameter));
				case var _ when key == ClientContextKey.Project.Language.Name:
					return ProjectOf(parameter)?.Language ?? string.Empty;
				case var _ when key == ClientContextKey.Project.IsReadOnly.Name:
					return Flag(ProjectOf(parameter)?.IsReadOnly);
				case var _ when key == ClientContextKey.Solution.IsBuilding.Name:
					return Flag(SD.BuildService.IsBuilding);
				case var _ when key == ClientContextKey.Solution.ProjectCount.Name: {
					var solution = SD.ProjectService.CurrentSolution;
					return solution == null ? string.Empty : solution.Projects.Count().ToString(System.Globalization.CultureInfo.InvariantCulture);
				}
				case var _ when key == ClientContextKey.Solution.IsReadOnly.Name:
					return Flag(SD.ProjectService.CurrentSolution?.IsReadOnly);
				default:
					if (key.StartsWith(ClientContextKey.ExtensionSetting.Prefix, StringComparison.Ordinal))
						return SD.PropertyService.Get<string>(SDExtensibilityHost.SettingKey(key.Substring(ClientContextKey.ExtensionSetting.Prefix.Length)), null) ?? string.Empty;
					if (key.StartsWith(ClientContextKey.Project.BuildPropertyPrefix, StringComparison.Ordinal))
						return BuildPropertyOf(ProjectOf(parameter), key.Substring(ClientContextKey.Project.BuildPropertyPrefix.Length));
					return ShellContextKey.GetValue(key, parameter);
			}
		}

		/// <summary>The project's evaluated MSBuild property, empty when it is not set or the project is not an MSBuild one.</summary>
		static string BuildPropertyOf(IProject project, string name)
			=> (project as MSBuildBasedProject)?.GetEvaluatedProperty(name) ?? string.Empty;

		/// <summary>The project's capabilities, separated by ';'; empty without a project.</summary>
		static string CapabilitiesOf(IProject project)
			=> project == null ? string.Empty : string.Join(";", ProjectFileFacts.CapabilitiesOf(project));

		static string TargetFrameworksOf(IProject project)
			=> project == null ? string.Empty : string.Join(";", ProjectTargetFrameworkService.GetTargetFrameworks(project));

		static string SelectionPathOf(object parameter)
			=> SDExtensibilityHost.SelectedPathOf(parameter) ?? SD.Workbench?.ActiveViewContent?.PrimaryFileName?.ToString() ?? string.Empty;

		static string Flag(bool? value) => value == null ? string.Empty : value.Value ? "true" : "false";

		internal static IProject ProjectOf(object parameter)
		{
			if (parameter is IProject project)
				return project;
			// A Solution Explorer node names its project file.
			string selected = SDExtensibilityHost.SelectedPathOf(parameter);
			if (!string.IsNullOrEmpty(selected)) {
				var solution = SD.ProjectService.CurrentSolution;
				var named = solution?.Projects.FirstOrDefault(p => p.FileName != null && FileUtility.IsEqualFileName(p.FileName.ToString(), selected));
				if (named != null)
					return named;
			}
			return SD.ProjectService.CurrentProject;
		}

		/// <summary>True when <paramref name="pattern"/> matches any of <paramref name="values"/>; false without values.</summary>
		public static bool MatchesAny(string pattern, System.Collections.Generic.IEnumerable<string> values)
		{
			if (pattern == null || values == null)
				return false;
			Regex regex = RegexOf(pattern);
			return values.Any(v => v != null && regex.IsMatch(v));
		}

		static Regex RegexOf(string pattern) => patterns.GetOrAdd(pattern, p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

		public static bool Matches(string key, string pattern, Func<string, string> valueOf)
		{
			if (string.IsNullOrEmpty(key) || pattern == null)
				return false;
			string value = valueOf(key);
			if (value == null)
				return false;
			return RegexOf(pattern).IsMatch(value);
		}
	}

	/// <summary>What the project keys read from a project file: its SDKs and package references, each ';'-separated.</summary>
	public readonly struct ProjectFileFacts
	{
		public ProjectFileFacts(string sdks, string packageReferences, string enabledFrameworks = "", bool multiTarget = false, bool sharedProjectReferences = false, string referenceKinds = "", bool launchProfiles = false, bool folderPublish = false)
		{
			FolderPublish = folderPublish;
			LaunchProfiles = launchProfiles;
			ReferenceKinds = referenceKinds ?? string.Empty;
			MultiTarget = multiTarget;
			SharedProjectReferences = sharedProjectReferences;
			Sdks = sdks;
			PackageReferences = packageReferences;
			EnabledFrameworks = enabledFrameworks ?? string.Empty;
		}

		/// <summary>The UI framework switches the project sets to true (UseWPF, UseWindowsForms, UseMaui), ";"-separated.</summary>
		public string EnabledFrameworks { get; }

		public string Sdks { get; }

		/// <summary>True when the project's TargetFrameworks property names more than one framework.</summary>
		public bool MultiTarget { get; }

		/// <summary>True when the project file imports a shared project's items (a .projitems file).</summary>
		public bool SharedProjectReferences { get; }

		/// <summary>The extra reference item types the project file declares (COMReference, SDKReference), ";"-separated.</summary>
		public string ReferenceKinds { get; }

		/// <summary>True when the project has a Properties/launchSettings.json beside its file.</summary>
		public bool LaunchProfiles { get; }

		/// <summary>True when the project has publish profiles (Properties/PublishProfiles/*.pubxml).</summary>
		public bool FolderPublish { get; }

		public string PackageReferences { get; }

		/// <summary>The capabilities of an open project (<see cref="ProjectCapability"/>).</summary>
		public static System.Collections.Generic.IReadOnlyList<string> CapabilitiesOf(IProject project)
			=> Read(project.FileName?.ToString()).CapabilitiesFor(project.Language, project is MSBuildBasedProject msbuild ? IsTestProject(msbuild.GetEvaluatedProperty) : null);

		/// <summary>
		/// The one rule for a test project, for the Unit Tests pad and for <see cref="ProjectCapability.TestContainer"/>. The
		/// packages of the test frameworks set these properties, so a new project becomes a test project with its restore.
		/// </summary>
		public static bool IsTestProject(Func<string, string> getProperty)
			=> string.Equals(getProperty("IsTestProject"), "true", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(getProperty("IsTestingPlatformApplication"), "true", StringComparison.OrdinalIgnoreCase);

		/// <summary>The capabilities from the language and these facts.</summary>
		/// <param name="isTestProject">What <see cref="IsTestProject"/> says; null when only the file is known.</param>
		public System.Collections.Generic.IReadOnlyList<string> CapabilitiesFor(string language, bool? isTestProject = null)
		{
			var capabilities = new System.Collections.Generic.List<string>();
			switch ((language ?? string.Empty).Trim().ToUpperInvariant()) {
				case "C#": case "CSHARP":
					capabilities.Add(ProjectCapability.CSharp);
					break;
				case "VB": case "VBNET": case "VB.NET":
					capabilities.Add(ProjectCapability.VB);
					break;
				case "F#": case "FSHARP":
					capabilities.Add(ProjectCapability.FSharp);
					break;
			}
			if (capabilities.Count > 0)
				capabilities.Add(ProjectCapability.Managed);
			switch ((language ?? string.Empty).Trim().ToUpperInvariant()) {
				case "C++": case "CPP": case "VC": case "VISUALC":
					capabilities.Add(ProjectCapability.VisualC);
					break;
				case "JAVASCRIPT": case "JS":
					capabilities.Add(ProjectCapability.JavaScript);
					break;
				case "TYPESCRIPT": case "TS":
					capabilities.Add(ProjectCapability.TypeScript);
					break;
			}
			string[] sdks = Split(Sdks), packages = Split(PackageReferences);
			if (sdks.Length > 0)
				capabilities.Add(ProjectCapability.CPS);
			if (isTestProject ?? (packages.Any(p => p.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase))
				|| sdks.Any(s => s.StartsWith("MSTest.Sdk", StringComparison.OrdinalIgnoreCase))))
				capabilities.Add(ProjectCapability.TestContainer);
			if (sdks.Any(s => s.Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)))
				capabilities.Add(ProjectCapability.AspNetCore);
			string[] frameworks = Split(EnabledFrameworks);
			if (frameworks.Contains("UseWPF", StringComparer.OrdinalIgnoreCase))
				capabilities.Add(ProjectCapability.WPF);
			if (frameworks.Contains("UseWindowsForms", StringComparer.OrdinalIgnoreCase))
				capabilities.Add(ProjectCapability.WindowsForms);
			if (frameworks.Contains("UseMaui", StringComparer.OrdinalIgnoreCase))
				capabilities.Add(ProjectCapability.Maui);
			// What OpenDevelop's project system offers every .NET project: references and source items declared in the
			// project file, which the user may add to; an SDK-style project adds package references and file globs.
			if (capabilities.Contains(ProjectCapability.Managed)) {
				capabilities.Add(ProjectCapability.AssemblyReferences);
				capabilities.Add(ProjectCapability.ProjectReferences);
				capabilities.Add(ProjectCapability.DeclaredSourceItems);
				capabilities.Add(ProjectCapability.UserSourceItems);
				// Project Browser's "Edit Project File" opens any project's file in the editor while it stays loaded.
				capabilities.Add(ProjectCapability.OpenProjectFile);
				// The Add Reference window offers the solution's projects and browsing for assembly files.
				capabilities.Add(ProjectCapability.ReferenceManagerProjects);
				capabilities.Add(ProjectCapability.ReferenceManagerBrowse);
				if (sdks.Length > 0) {
					capabilities.Add(ProjectCapability.PackageReferences);
					capabilities.Add(ProjectCapability.UseFileGlobs);
					// Project Browser shows an SDK-style project's references under a "Dependencies" node.
					capabilities.Add(ProjectCapability.DependenciesTree);
				}
				if (MultiTarget)
					capabilities.Add(ProjectCapability.MultiTarget);
				if (SharedProjectReferences)
					capabilities.Add(ProjectCapability.SharedProjectReferences);
				string[] references = Split(ReferenceKinds);
				if (references.Contains("COMReference", StringComparer.OrdinalIgnoreCase))
					capabilities.Add(ProjectCapability.COMReferences);
				if (references.Contains("SDKReference", StringComparer.OrdinalIgnoreCase))
					capabilities.Add(ProjectCapability.SDKReferences);
				if (LaunchProfiles)
					capabilities.Add(ProjectCapability.LaunchProfiles);
				if (FolderPublish)
					capabilities.Add(ProjectCapability.FolderPublish);
				// The debugger applies C# edits to a running process (CSharpHotReloadSession).
				if (capabilities.Contains(ProjectCapability.CSharp))
					capabilities.Add(ProjectCapability.EditAndContinue);
			}
			return capabilities;
		}

		ProjectFileFacts WithFiles(bool launchProfiles, bool folderPublish)
			=> new ProjectFileFacts(Sdks, PackageReferences, EnabledFrameworks, MultiTarget, SharedProjectReferences, ReferenceKinds, launchProfiles, folderPublish);

		static string[] Split(string list) => (list ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

		/// <summary>Reads the project file; empty values when there is no file or it cannot be read.</summary>
		public static ProjectFileFacts Read(string projectFile)
		{
			if (string.IsNullOrEmpty(projectFile) || !System.IO.File.Exists(projectFile))
				return new ProjectFileFacts(string.Empty, string.Empty);
			try {
				var facts = Parse(System.Xml.Linq.XDocument.Load(projectFile));
				string properties = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(projectFile) ?? string.Empty, "Properties");
				string publishProfiles = System.IO.Path.Combine(properties, "PublishProfiles");
				return facts.WithFiles(System.IO.File.Exists(System.IO.Path.Combine(properties, "launchSettings.json")),
					System.IO.Directory.Exists(publishProfiles) && System.IO.Directory.EnumerateFiles(publishProfiles, "*.pubxml").Any());
			} catch (Exception ex) when (ex is System.IO.IOException || ex is System.Xml.XmlException || ex is UnauthorizedAccessException) {
				return new ProjectFileFacts(string.Empty, string.Empty);
			}
		}

		public static ProjectFileFacts Parse(System.Xml.Linq.XDocument project)
		{
			var root = project.Root;
			if (root == null)
				return new ProjectFileFacts(string.Empty, string.Empty);
			var sdks = ((string)root.Attribute("Sdk") ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
				.Concat(root.Elements().Where(e => e.Name.LocalName == "Sdk").Select(e => (string)e.Attribute("Name")))
				.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim());
			var packages = root.Descendants().Where(e => e.Name.LocalName == "PackageReference")
				.Select(e => (string)e.Attribute("Include") ?? (string)e.Attribute("Update"))
				.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim());
			var frameworks = root.Descendants().Where(e => e.Name.LocalName is "UseWPF" or "UseWindowsForms" or "UseMaui"
					&& string.Equals(e.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
				.Select(e => e.Name.LocalName).Distinct(StringComparer.OrdinalIgnoreCase);
			bool multiTarget = root.Descendants().Where(e => e.Name.LocalName == "TargetFrameworks")
				.Any(e => Split(e.Value).Count(f => !string.IsNullOrWhiteSpace(f)) > 1);
			bool shared = root.Descendants().Where(e => e.Name.LocalName == "Import")
				.Any(e => ((string)e.Attribute("Project") ?? string.Empty).Trim().EndsWith(".projitems", StringComparison.OrdinalIgnoreCase));
			return new ProjectFileFacts(string.Join(";", sdks), string.Join(";", packages), string.Join(";", frameworks), multiTarget, shared,
				string.Join(";", root.Descendants().Select(e => e.Name.LocalName).Where(n => n is "COMReference" or "SDKReference").Distinct()));
		}
	}
}
