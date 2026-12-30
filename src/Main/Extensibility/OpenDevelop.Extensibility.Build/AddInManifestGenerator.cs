using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OpenDevelop.Extensibility.Commands;
using CommandState = OpenDevelop.Extensibility.Hosting.CommandState;

namespace OpenDevelop.Extensibility.Build
{
	/// <summary>
	/// Builds the <c>.addin</c> manifest of an extension assembly from its <see cref="ContributionAttribute"/> classes,
	/// the way VisualStudio.Extensibility derives its extension.json at build time: the IDE keeps loading the
	/// assembly lazily, from the manifest, and the extension author writes only C#.
	/// </summary>
	/// <remarks>
	/// Configuration properties (<see cref="Extension.ExtensionConfiguration"/>, <see cref="Command.CommandConfiguration"/>)
	/// are read from an uninitialized instance: they must describe the contribution without constructor state or
	/// injected services, which the build cannot supply.
	/// </remarks>
	public static class AddInManifestGenerator
	{
		/// <summary>Where the manifest lists the tool windows placed in the document area.</summary>
		public const string DocumentWindowsPath = "/OpenDevelop/Extensibility/DocumentWindows";

		/// <summary>Where generated manifests list debugger visualizers (the debugger reads the codons, never builds them).</summary>
		public const string DebuggerVisualizersPath = "/OpenDevelop/Extensibility/DebuggerVisualizers";

		/// <summary>The IDE runs the commands under this path at startup when it opens no solution or file.</summary>
		public const string NothingLoadedPath = "/SharpDevelop/Workbench/AutostartNothingLoaded";

		/// <summary>
		/// The IDE runs the commands under this path at every startup, once the main window has rendered. Not
		/// /SharpDevelop/Autostart, which runs before the workbench and its main-thread message loop exist.
		/// </summary>
		public const string StartupPath = "/OpenDevelop/Extensibility/Startup";

		/// <summary>The dotnet new template folders extensions ship (Template codons, path relative to the add-in folder).</summary>
		public const string TemplatesPath = "/OpenDevelop/Extensibility/Templates";

		/// <summary>The editors files open in (DisplayBinding codons).</summary>
		public const string DisplayBindingsPath = "/SharpDevelop/Workbench/DisplayBindings";

		/// <summary>The shared design canvas add-in's import, which every extension with a Designer gets.</summary>
		public const string DesignerCanvasImport = "ICSharpCode.DesignerCanvas/ICSharpCode.DesignerCanvas.dll";

		/// <summary>The canvas add-in's generic display binding a Designer codon names.</summary>
		public const string DesignerBindingClass = "ICSharpCode.SharpDevelop.Designer.Surface.ContributedDesignerDisplayBinding";
		/// <summary>The binding of a designer that names a XAML dialect: it declares the dialect to the workbench's routing.</summary>
		public const string XamlDesignerBindingClass = "ICSharpCode.SharpDevelop.Designer.Surface.ContributedXamlDesignerDisplayBinding";

		/// <summary>The single-file generators project items name in their Generator metadata (CustomTool codons).</summary>
		public const string CustomToolsPath = "/SharpDevelop/CustomTools";

		/// <summary>The file dialogs' filters (FileFilter codons).</summary>
		public const string FileFilterPath = "/SharpDevelop/Workbench/FileFilter";

		/// <summary>The project browser's file icons (Icon codons).</summary>
		public const string FileIconsPath = "/Workspace/Icons";

		/// <summary>The text editor's completion bindings (CodeCompletionBinding codons).</summary>
		public const string CodeCompletionPath = "/SharpDevelop/ViewContent/TextEditor/CodeCompletion";

		/// <summary>The TextMate languages of file types (<see cref="Documents.FileType.TextMateLanguage"/>), read by the editor.</summary>
		public const string TextMateLanguagesPath = "/SharpDevelop/ViewContent/TextEditor/TextMateLanguages";

		/// <summary>The services extensions share between processes (the IDE's BrokeredServiceDescriptor.Path).</summary>
		public const string BrokeredServicesPath = "/OpenDevelop/Extensibility/BrokeredServices";

		/// <summary>The text editor's extensions (TextEditorExtension codons).</summary>
		public const string TextEditorExtensionsPath = "/SharpDevelop/ViewContent/TextEditor/Extensions";

		/// <summary>Project behaviors (HostContributionKind.ProjectBehavior).</summary>
		public const string ProjectBehaviorsPath = "/SharpDevelop/Workbench/ProjectBehaviors";

		/// <summary>Language bindings (HostContributionKind.LanguageBinding).</summary>
		public const string LanguageBindingsPath = "/SharpDevelop/Workbench/LanguageBindings";

		/// <summary>The Hot Reload adapters (Class codons, HostContributionKind.HotReloadAdapter).</summary>
		public const string HotReloadAdaptersPath = "/SharpDevelop/HotReload/Adapters";

		/// <summary>The parsers of the IDE's Roslyn workspace (FileType.UsesRoslyn).</summary>
		public const string ParsersPath = "/SharpDevelop/Parser";

		/// <summary>Display bindings for URLs (HostContribution.UrlDisplayBinding).</summary>
		public const string UrlDisplayBindingsPath = "/SharpDevelop/Workbench/DisplayBindings/UrlBased";

		/// <summary>Where the IDE looks for the providers of a <see cref="HostService"/>.</summary>
		public static string ServicePath(HostService service) => service switch {
			HostService.NavigateToEntity => "/SharpDevelop/Services/NavigateToEntityService",
			HostService.DecompiledSourceNavigator => "/SharpDevelop/Services/DecompiledSourceNavigator",
			HostService.DecompiledSymbolProvider => "/SharpDevelop/Services/DecompiledSymbolProvider",
			HostService.LayoutTemplate => "/SharpDevelop/Workbench/LayoutTemplates",
			HostService.ReadOnlyNodes => "/SharpDevelop/Services/ReadOnlyNodeProviders",
			_ => throw new ArgumentOutOfRangeException(nameof(service)),
		};

		/// <summary>The launch target drop-down's device sources (<c>LaunchTargetDeviceSources.AddInPath</c>).</summary>
		public const string LaunchTargetDeviceSourcesPath = "/SharpDevelop/Workbench/LaunchTargetDeviceSources";

		/// <summary>The IDE's services (Service codons, from a <see cref="HostContributionKind.ServiceContract"/>).</summary>
		public const string ServicesPath = "/SharpDevelop/Services";

		/// <summary>The tree node factories of the IDE's model trees.</summary>
		public const string TreeNodeFactoriesPath = "/SharpDevelop/TreeNodeFactories";

		/// <summary>The text editor's tooltip providers (ToolTipRequestService).</summary>
		public const string TextEditorToolTipsPath = "/SharpDevelop/ViewContent/TextEditor/ToolTips";

		/// <summary>The extensions' own ways to start a kind of project (ProjectLauncher codons).</summary>
		public const string ProjectLaunchersPath = "/SharpDevelop/Workbench/ProjectLaunchers";

		/// <summary>The extensions' test providers for the Unit Tests pad (TestProvider codons).</summary>
		public const string TestProvidersPath = "/SharpDevelop/UnitTesting/TestProviders";

		/// <summary>The extensions' debuggers of launch.json configuration types (DebugConfigurationProvider codons).</summary>
		public const string DebugConfigurationProvidersPath = "/SharpDevelop/Workbench/DebugConfigurationProviders";

		/// <summary>The extensions' runners of single files (FileRunner codons).</summary>
		public const string FileRunnersPath = "/SharpDevelop/Workbench/FileRunners";

		/// <summary>The text editor's inline completion sources (InlineCompletionSource codons).</summary>
		public const string InlineCompletionSourcesPath = "/SharpDevelop/ViewContent/TextEditor/InlineCompletionSources";

		/// <summary>The codon of the document language's tooltips (AvalonEdit.AddIn's XmlDocToolTips).</summary>
		public const string LanguageToolTipsId = "LanguageToolTips";

		/// <summary>The IDE's binding for a ProjectLanguage without a binding class: its projects load as plain MSBuild projects.</summary>
		public const string MSBuildProjectBindingClass = "ICSharpCode.SharpDevelop.Project.MSBuildProjectBinding";

		/// <summary>The project bindings (ProjectBinding codons, from a ProjectLanguage).</summary>
		public const string ProjectBindingsPath = "/SharpDevelop/Workbench/ProjectBindings";

		/// <summary>The Open Solution dialog's filters (FileFilter codons, from a ProjectLanguage).</summary>
		public const string ProjectFileFilterPath = "/SharpDevelop/Workbench/Combine/FileFilter";

		/// <summary>The MSBuild tasks reported as compiling (String codons, from a ProjectLanguage).</summary>
		public const string CompileTaskNamesPath = "/SharpDevelop/MSBuildEngine/CompileTaskNames";
		/// <summary>Root-level file names that make a folder a folder workspace (<c>ProjectLanguage.FolderMarkers</c>).</summary>
		public const string FolderMarkersPath = "/Workspace/FolderMarkers";

		/// <summary>The languages' embedded file templates (TemplateFile codons, from a ProjectLanguage).</summary>
		public const string BackendTemplatesPath = "/SharpDevelop/BackendBindings/Templates";

		/// <summary>Project Options of one language: this path plus "/" plus the language id (from a ProjectLanguage).</summary>
		public const string ProjectOptionsRootPath = "/SharpDevelop/BackendBindings/ProjectOptions";

		/// <summary>The workbench's pads (Pad codons).</summary>
		public const string PadsPath = "/SharpDevelop/Workbench/Pads";

		/// <summary>The root of Tools &gt; Options, where an options group is a node of its own.</summary>
		public const string OptionsDialogPath = "/SharpDevelop/Dialogs/OptionsDialog";

		/// <summary>The Tools &gt; Options node of an <see cref="OptionsCategory"/> (HostContributionKind.OptionsPanel).</summary>
		public static string OptionsPath(OptionsCategory category) => "/SharpDevelop/Dialogs/OptionsDialog/" + category switch {
			OptionsCategory.General => "UIOptions",
			OptionsCategory.Coding => "CodingOptions",
			OptionsCategory.TextEditor => "TextEditorOptions",
			OptionsCategory.Tools => "ToolsOptions",
			_ => throw new NotSupportedException("Unknown options category " + category),
		};

		/// <summary>The AddInTree path a host contribution (other than a toolbar control) is declared in.</summary>
		public static string HostContributionPath(HostContribution contribution) => contribution.Kind switch {
			HostContributionKind.ProjectBehavior => ProjectBehaviorsPath,
			HostContributionKind.ProjectOptionsPanel => ProjectOptionsPath,
			HostContributionKind.LanguageBinding => LanguageBindingsPath,
			HostContributionKind.Pad => PadsPath,
			HostContributionKind.OptionsPanel => contribution.OptionsGroup != null ? OptionsDialogPath : OptionsPath(contribution.OptionsCategory),
			HostContributionKind.TextEditorExtension => TextEditorExtensionsPath,
			HostContributionKind.ProjectTemplateCommand => contribution.TemplateCommandPath!.Substring(0, contribution.TemplateCommandPath.LastIndexOf('/')),
			HostContributionKind.EmbeddedTemplates => BackendTemplatesPath,
			HostContributionKind.DisplayBinding => contribution.UrlBased ? UrlDisplayBindingsPath : DisplayBindingsPath,
			HostContributionKind.ServiceProvider => ServicePath(contribution.ProvidedService),
			HostContributionKind.Parser => ParsersPath,
			HostContributionKind.CodeCompletionBinding => CodeCompletionPath,
			HostContributionKind.HotReloadAdapter => HotReloadAdaptersPath,
			HostContributionKind.ServiceContract => ServicesPath,
			HostContributionKind.TreeNodeFactory => TreeNodeFactoriesPath,
			HostContributionKind.LaunchTargetDeviceSource => LaunchTargetDeviceSourcesPath,
			HostContributionKind.TextEditorToolTipProvider => TextEditorToolTipsPath,
			HostContributionKind.ContractImplementation => HostContribution.ContractImplementationsPath(contribution.Contract!),
			_ => throw new NotSupportedException("Unknown host contribution " + contribution.Kind),
		};

		/// <summary>Project Options tabs of managed projects (HostContributionKind.ProjectOptionsPanel).</summary>
		public const string ProjectOptionsPath = "/SharpDevelop/BackendBindings/ProjectOptions/AllManaged";

		/// <summary>Parses <c>name=value;name=value</c>; empty entries are skipped.</summary>
		public static IReadOnlyList<KeyValuePair<string, string>> ParseAttributes(string text)
		{
			var result = new List<KeyValuePair<string, string>>();
			foreach (string entry in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				int equals = entry.IndexOf('=');
				if (equals <= 0)
					throw new ArgumentException("An add-in attribute is name=value: " + entry);
				result.Add(new(entry[..equals].Trim(), entry[(equals + 1)..].Trim()));
			}
			return result;
		}

		/// <param name="extraAttributes">Attributes added to the root <c>AddIn</c> element, or replacing a generated one.</param>
		/// <param name="addInImports">
		/// Assemblies of other add-ins an in-process extension uses, as <c>AddInIdentity/Assembly.dll</c>: each becomes a
		/// preloaded dependency and an import of that add-in's copy, so one assembly identity is loaded once.
		/// </param>
		// The element a placement's items go in: its <Path>, or, for a submenu, the Menu item inside its parent's container
		// (created by the first command placed in it), whose children the AddInTree finds under parent path + "/" + id.
		/// <summary>The IDE pads that VS's well-known tool window GUIDs (ToolWindowGuids80) name.</summary>
		static readonly Dictionary<Guid, string> KnownToolWindowPads = new() {
			[new Guid("3AE79031-E1BC-11D0-8F78-00A0C9110057")] = "ICSharpCode.SharpDevelop.Project.ProjectBrowserPad", // Solution Explorer
			[new Guid("D78612C7-9962-4B83-95D9-268046DAD23A")] = "ICSharpCode.SharpDevelop.Gui.ErrorListPad", // Error List
			[new Guid("34E76E81-EE4A-11D0-AE2E-00A0C90FFFC3")] = "ICSharpCode.SharpDevelop.Gui.CompilerMessageView", // Output
			[new Guid("EEFA5220-E298-11D0-8F78-00A0C9110057")] = "ICSharpCode.SharpDevelop.Gui.PropertyPad", // Properties
			[new Guid("B1E99781-AB81-11D0-B683-00AA00A3EE26")] = "ICSharpCode.SharpDevelop.Gui.ToolsPad", // Toolbox
			[new Guid("4A9B7E51-AA16-11D0-A8C5-00A0C921A4D2")] = "ICSharpCode.SharpDevelop.Gui.TaskListPad", // Task List
			[new Guid("C9C0AE26-AA77-11D2-B3F0-0000F87570EE")] = "ICSharpCode.SharpDevelop.Dom.ClassBrowser.ClassBrowserPad", // Class View
			[new Guid("25F7E850-FFA1-11D0-B63F-00A0C922E851")] = "ICSharpCode.SharpDevelop.Gui.OutlinePad", // Document Outline
			[new Guid("0F887920-C2B6-11D2-9375-0080C747D9A0")] = "ICSharpCode.SharpDevelop.Editor.Search.SearchResultsPad", // Find Results 1
			[new Guid("A0C5197D-0AC7-4B63-97CD-8872A789D233")] = "ICSharpCode.SharpDevelop.Editor.Bookmarks.BookmarkPad", // Bookmarks
			[new Guid("588470CC-84F8-4A57-9AC4-86BCA0625FF4")] = "ICSharpCode.SharpDevelop.Gui.DefinitionViewPad", // Code Definition Window
		};

		/// <summary>The pad class a DockedTo placement names: a well-known VS tool window, or one of the assembly's tool windows by its type GUID.</summary>
		static string DockTargetPad(Guid target, Type[] toolWindows, Type owner)
		{
			if (KnownToolWindowPads.TryGetValue(target, out string? known))
				return known;
			Type? window = toolWindows.FirstOrDefault(t => t.GUID == target);
			if (window == owner)
				throw new InvalidOperationException($"{owner.FullName} cannot be docked to itself.");
			return window?.FullName
				?? throw new InvalidOperationException($"{owner.FullName} is docked to tool window {target:D}, which is neither a known Visual Studio tool window nor a tool window of this extension.");
		}

		static XElement Container(List<(string Path, XElement Element)> paths, CommandPlacement placement)
		{
			if (placement.Parent is { } parent) {
				XElement container = Container(paths, parent);
				// A submenu with a visibility constraint sits inside its ComplexCondition.
				XElement? menu = container.Elements("MenuItem").Concat(container.Elements("ComplexCondition").Elements("MenuItem")).Concat(container.Elements("ToolbarItem"))
					.FirstOrDefault(e => (string?)e.Attribute("id") == placement.SubmenuId && (string?)e.Attribute("type") is "Menu" or "DropDownButton");
				if (menu is null && placement.DropDownIcon != null) {
					// A drop-down button: the IDE builds its menu from the items under the button's id.
					menu = new XElement("ToolbarItem",
						new XAttribute("id", placement.SubmenuId!),
						new XAttribute("type", "DropDownButton"),
						new XAttribute("tooltip", placement.SubmenuDisplayName!),
						new XAttribute("icon", placement.DropDownIcon.Value.Name));
					if (placement.SubmenuSeparatorBefore)
						container.Add(Ordered(new XElement("ToolbarItem", new XAttribute("type", "Separator"),
							new XAttribute("id", placement.SubmenuId + ".Separator")), placement.SubmenuOrder));
					container.Add(Ordered(menu, placement.SubmenuOrder));
				}
				if (menu is null) {
					var (submenuBefore, submenuAfter) = !string.IsNullOrEmpty(placement.SubmenuInsertBefore) || !string.IsNullOrEmpty(placement.SubmenuInsertAfter)
						? (placement.SubmenuInsertBefore, placement.SubmenuInsertAfter)
						: DefaultInsertPosition(placement.AddInTreePath.Substring(0, placement.AddInTreePath.LastIndexOf('/')));
					menu = new XElement("MenuItem",
						new XAttribute("id", placement.SubmenuId!),
						new XAttribute("label", placement.SubmenuDisplayName!),
						new XAttribute("type", "Menu"),
						string.IsNullOrEmpty(submenuBefore) ? null : new XAttribute("insertbefore", submenuBefore),
						string.IsNullOrEmpty(submenuAfter) ? null : new XAttribute("insertafter", submenuAfter));
					if (placement.SubmenuSeparatorBefore)
						container.Add(Ordered(new XElement("MenuItem", new XAttribute("type", "Separator"),
							new XAttribute("id", placement.SubmenuId + ".Separator")), placement.SubmenuOrder));
					container.Add(Ordered(Constrain(menu, placement.SubmenuVisibleWhen, "Exclude"), placement.SubmenuOrder));
				}
				return menu;
			}
			XElement? path = paths.FirstOrDefault(p => p.Path == placement.AddInTreePath).Element;
			if (path is null) {
				path = new XElement("Path", new XAttribute("name", placement.AddInTreePath));
				paths.Add((placement.AddInTreePath, path));
			}
			return path;
		}

		/// <summary>
		/// The root attribute that carries <see cref="ExtensionMetadata.InstallationTargetOperatingSystems"/>; the add-in
		/// tree reads it (ICSharpCode.Core.AddIn.SupportedOperatingSystemsAttribute, which has no reference to this
		/// assembly). An attribute, not a Manifest child: an IDE that predates it ignores an unknown root attribute but
		/// rejects an unknown Manifest node.
		/// </summary>
		public const string SupportedOperatingSystemsAttribute = "supportedOperatingSystems";

		/// <summary>
		/// The attribute's value: the names the add-in tree compares ("windows", "macos", "linux"), separated by
		/// spaces; null when the extension does not restrict its operating systems.
		/// </summary>
		public static string? SupportedOperatingSystemsValue(OperatingSystems? operatingSystems)
		{
			if (operatingSystems is not OperatingSystems value)
				return null;
			var names = new List<string>();
			if (value.HasFlag(OperatingSystems.Windows))
				names.Add("windows");
			if (value.HasFlag(OperatingSystems.MacOS))
				names.Add("macos");
			if (value.HasFlag(OperatingSystems.Linux))
				names.Add("linux");
			if (names.Count == 0)
				throw new InvalidOperationException("ExtensionMetadata.InstallationTargetOperatingSystems names no operating system; leave it null to support all of them.");
			return string.Join(" ", names);
		}

		/// <summary>Where an extension's <see cref="Settings.FeatureFlag"/>s are listed for the IDE's Preview Features options page.</summary>
		public const string FeatureFlagsPath = "/SharpDevelop/FeatureFlags";

		/// <summary>Where an extension's <see cref="Shell.Walkthrough"/>s are listed.</summary>
		public const string WalkthroughsPath = "/SharpDevelop/Workbench/Walkthroughs";

		/// <summary>
		/// The root attribute that carries <see cref="ExtensionMetadata.InstallationTargetArchitecture"/>, as
		/// <see cref="SupportedOperatingSystemsAttribute"/> does the operating systems.
		/// </summary>
		public const string SupportedArchitecturesAttribute = "supportedArchitectures";

		/// <summary>The attribute's value ("x64", "arm64", separated by spaces); null when the extension does not restrict them.</summary>
		public static string? SupportedArchitecturesValue(ProcessorArchitectures? architectures)
		{
			if (architectures is not ProcessorArchitectures value)
				return null;
			var names = new List<string>();
			if (value.HasFlag(ProcessorArchitectures.X64))
				names.Add("x64");
			if (value.HasFlag(ProcessorArchitectures.Arm64))
				names.Add("arm64");
			if (names.Count == 0)
				throw new InvalidOperationException("ExtensionMetadata.InstallationTargetArchitecture names no architecture; leave it null to support all of them.");
			return string.Join(" ", names);
		}

		/// <summary>
		/// <see cref="ExtensionMetadata.InstallationTargetVersion"/> as the version range of a Dependency on the IDE
		/// ("SharpDevelop", its add-in identity). The add-in manager includes both ends and ignores the parts an end leaves out,
		/// so an excluded upper end becomes the last version before it.
		/// </summary>
		public static string IdeVersionRange(string range)
		{
			string text = range.Trim();
			Exception Invalid(string why) => new InvalidOperationException($"ExtensionMetadata.InstallationTargetVersion \"{range}\" {why}; write a lowest version (6.1) or a range ([6.1,7.0)).");
			Version ParseEnd(string end) => Version.TryParse(end.Trim(), out Version? version) ? version : throw Invalid($"has \"{end.Trim()}\", which is no version with at least two parts");
			const string Last = "2147483647.2147483647";
			if (text.Length > 0 && text[0] is not ('[' or '('))
				return ParseEnd(text) + "-" + Last;
			string[] ends = text.Length < 2 ? Array.Empty<string>() : text[1..^1].Split(',');
			if (ends.Length != 2 || text[^1] is not (']' or ')'))
				throw Invalid("is no version range");
			bool openStart = string.IsNullOrWhiteSpace(ends[0]), openEnd = string.IsNullOrWhiteSpace(ends[1]);
			if (text[0] == '(' && !openStart)
				throw Invalid("excludes its lowest version, which the add-in manager cannot check");
			Version lowest = openStart ? new Version(0, 0) : ParseEnd(ends[0]);
			if (openEnd)
				return lowest + "-" + Last;
			Version highest = ParseEnd(ends[1]);
			if (lowest > highest || (text[^1] == ')' && lowest == highest))
				throw Invalid("contains no version");
			return lowest + "-" + (text[^1] == ']' ? highest : Before(highest) ?? throw Invalid("contains no version"));
		}

		// The last version before this one, leaving out the parts that no longer matter: 7.0 gives 6.2147483647, 7.2.3 gives 7.2.2.
		static Version? Before(Version version)
		{
			if (version.Revision > 0)
				return new Version(version.Major, version.Minor, version.Build, version.Revision - 1);
			if (version.Build > 0)
				return new Version(version.Major, version.Minor, version.Build - 1);
			if (version.Minor > 0)
				return new Version(version.Major, version.Minor - 1);
			return version.Major > 0 ? new Version(version.Major - 1, int.MaxValue) : null;
		}

		/// <summary>
		/// The root attributes the AddIn manager shows an extension with, checked here so that a mistake is a build error
		/// rather than a link that does nothing.
		/// </summary>
		public static IEnumerable<XAttribute> PresentationAttributes(ExtensionMetadata metadata)
		{
			string? Web(string? text) => Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.AbsoluteUri : null;
			string Packaged(string property, string text, string[] extensions)
			{
				string path = text.Replace('\\', '/');
				if (Path.IsPathRooted(path) || path.Contains(':') || path.Split('/').Any(part => part is "" or "." or ".."))
					throw new InvalidOperationException($"ExtensionMetadata.{property} \"{text}\" must be a relative path inside the package.");
				if (!extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
					throw new InvalidOperationException($"ExtensionMetadata.{property} \"{text}\" must be one of {string.Join(", ", extensions)}.");
				return path;
			}
			string[] documents = { ".txt", ".md", ".rtf", ".html", ".htm", ".pdf" };
			string[] pictures = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico" };
			if (!string.IsNullOrWhiteSpace(metadata.License))
				yield return new XAttribute("license", Web(metadata.License) ?? Packaged(nameof(metadata.License), metadata.License, documents));
			if (!string.IsNullOrWhiteSpace(metadata.MoreInfo))
				yield return new XAttribute("url", Web(metadata.MoreInfo) ?? throw new InvalidOperationException($"ExtensionMetadata.MoreInfo \"{metadata.MoreInfo}\" must be an http or https address."));
			if (!string.IsNullOrWhiteSpace(metadata.ReleaseNotes))
				yield return new XAttribute("releaseNotes", Web(metadata.ReleaseNotes) ?? Packaged(nameof(metadata.ReleaseNotes), metadata.ReleaseNotes, documents));
			if (!string.IsNullOrWhiteSpace(metadata.Icon))
				yield return new XAttribute("icon", Packaged(nameof(metadata.Icon), metadata.Icon, pictures));
			if (!string.IsNullOrWhiteSpace(metadata.PreviewImage))
				yield return new XAttribute("previewImage", Packaged(nameof(metadata.PreviewImage), metadata.PreviewImage, pictures));
			string[] tags = (metadata.Tags ?? Array.Empty<string>()).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
			if (tags.FirstOrDefault(t => t.Contains(';')) is { } bad)
				throw new InvalidOperationException($"ExtensionMetadata.Tags \"{bad}\" contains ';', which separates tags in the manifest.");
			if (tags.Length > 0)
				yield return new XAttribute("tags", string.Join(";", tags));
			if (metadata.Preview)
				yield return new XAttribute("preview", "true");
		}

		/// <summary>The <c>DisplayBinding</c> codon of a declared designer (see doc/technotes/designer-extensibility.md).</summary>
		/// <param name="inProcess">Whether the extension declaring it is hosted in process, which a designer with its own view needs.</param>
		public static XElement DesignerBinding(Designers.Designer designer, bool inProcess)
		{
			Designers.DesignerHost host = designer.Host
				?? throw new InvalidOperationException($"Designer {designer.Id} names no Host.");
			var binding = new XElement("DisplayBinding",
				new XAttribute("id", designer.Id),
				new XAttribute("type", "Secondary"),
				new XAttribute("title", designer.DisplayName),
				new XAttribute("class", designer.XamlDialects != null ? XamlDesignerBindingClass : DesignerBindingClass),
				new XAttribute("fileNamePattern", designer.FileNamePattern
					?? @"\.(" + string.Join("|", designer.Extensions.Select(e => System.Text.RegularExpressions.Regex.Escape(e.Substring(1)))) + ")$"),
				new XAttribute("designerHost", host.Path),
				new XAttribute("designerRuntime", host.Runtime.ToString()),
				new XAttribute("designerPoolKey", host.PoolKey ?? designer.Id));
			if (designer.Claim != null)
				binding.Add(new XAttribute("designerClaim", designer.Claim.Serialize()));
			if (designer.ClaimTest != null) {
				if (designer.Claim != null)
					throw new InvalidOperationException($"Designer {designer.Id} has both a Claim and a ClaimTest.");
				if (!inProcess)
					throw new InvalidOperationException($"Designer {designer.Id} has a ClaimTest ({designer.ClaimTest.FullName}), which needs an Extension with RequiresInProcessHosting.");
				binding.Add(new XAttribute("designerClaimTest", designer.ClaimTest.FullName ?? designer.ClaimTest.Name));
			}
			if (designer.CodeBehind != null)
				binding.Add(new XAttribute("designerCodeBehind", designer.CodeBehind.FullName ?? designer.CodeBehind.Name));
			if (designer.HostLauncher != null)
				binding.Add(new XAttribute("designerHostLauncher", designer.HostLauncher.FullName ?? designer.HostLauncher.Name));
			if (designer.XamlDialects != null)
				binding.Add(new XAttribute("designerXamlDialects", string.Join(",", designer.XamlDialects)));
			if (designer.DialectHosts is { Count: > 0 } dialectHosts) {
				var unknown = dialectHosts.Keys.FirstOrDefault(dialect => designer.XamlDialects?.Contains(dialect, StringComparer.OrdinalIgnoreCase) != true);
				if (unknown != null)
					throw new InvalidOperationException($"Designer {designer.Id} has a host for dialect {unknown}, which is not one of its XamlDialects.");
				// dialect=runtime|path|pool;...
				binding.Add(new XAttribute("designerDialectHosts", string.Join(";", dialectHosts.Select(pair =>
					$"{pair.Key}={pair.Value.Runtime}|{pair.Value.Path}|{pair.Value.PoolKey ?? designer.Id + "." + pair.Key}"))));
			}
			if (designer.View != null) {
				if (!inProcess)
					throw new InvalidOperationException($"Designer {designer.Id} has its own View ({designer.View.FullName}), which needs an Extension with RequiresInProcessHosting.");
				binding.Add(new XAttribute("designerView", designer.View.FullName ?? designer.View.Name));
			}
			return binding;
		}

		public static XDocument Generate(Assembly assembly, IReadOnlyList<KeyValuePair<string, string>>? extraAttributes = null, IReadOnlyList<string>? addInImports = null, bool isHostAssembly = false)
		{
			ArgumentNullException.ThrowIfNull(assembly);
			Type[] contributions = GetLoadableTypes(assembly)
				.Where(t => t.IsClass && !t.IsAbstract && t.IsDefined(typeof(ContributionAttribute), inherit: false))
				.OrderBy(t => t.FullName, StringComparer.Ordinal)
				.ToArray();

			Type[] extensions = contributions.Where(t => typeof(Extension).IsAssignableFrom(t)).ToArray();
			if (extensions.Length > 1)
				throw new InvalidOperationException($"{assembly.GetName().Name} has more than one [Contribution] Extension: {string.Join(", ", extensions.Select(t => t.FullName))}.");
			ExtensionConfiguration? extensionConfiguration = extensions.Length == 1
				? ((Extension)RuntimeHelpers.GetUninitializedObject(extensions[0])).ExtensionConfiguration
				: null;
			ExtensionMetadata? metadata = extensionConfiguration?.Metadata;
			if (extensionConfiguration is { RequiresInProcessHosting: true, Kind: ExtensionKind.Workspace })
				throw new InvalidOperationException($"{extensions[0].FullName} is in process, so it cannot be a Workspace extension: an in-process extension stays beside the IDE's window.");

			string assemblyName = assembly.GetName().Name!;
			var addIn = new XElement("AddIn",
				new XAttribute("name", metadata?.DisplayName ?? assemblyName),
				new XAttribute("author", metadata?.PublisherName ?? ""),
				new XAttribute("description", metadata?.Description ?? ""),
				new XComment(" Generated from the assembly's [Contribution] classes by OpenDevelop.Extensibility.Build; do not edit. "),
				new XElement("Manifest",
					new XElement("Identity",
						new XAttribute("name", metadata?.Id ?? assemblyName),
						new XAttribute("version", (metadata?.Version ?? new Version(1, 0)).ToString())),
					// The contract this extension was built against; the IDE declares the contract it implements.
					new XElement("Dependency",
						new XAttribute("addin", ExtensibilityContract.AddInIdentity),
						new XAttribute("version", ExtensibilityContract.DependencyRange))),
				new XElement("Runtime",
					new XElement("Import", new XAttribute("assembly", isHostAssembly ? ":" + assemblyName : assemblyName + ".dll"))));

			if (SupportedOperatingSystemsValue(metadata?.InstallationTargetOperatingSystems) is string operatingSystems)
				addIn.Add(new XAttribute(SupportedOperatingSystemsAttribute, operatingSystems));
			if (SupportedArchitecturesValue(metadata?.InstallationTargetArchitecture) is string architectures)
				addIn.Add(new XAttribute(SupportedArchitecturesAttribute, architectures));
			if (metadata != null)
				addIn.Add(PresentationAttributes(metadata));
			if (!string.IsNullOrWhiteSpace(metadata?.InstallationTargetVersion))
				addIn.Element("Manifest")!.Add(new XElement("Dependency", new XAttribute("addin", "SharpDevelop"), new XAttribute("version", IdeVersionRange(metadata.InstallationTargetVersion))));

			// One <Path> per placement, in first-seen order; items keep the type order within a path.
			var paths = new List<(string Path, XElement Element)>();
			var shortcutsWritten = new HashSet<Type>();
			var commands = contributions.Where(t => typeof(Command).IsAssignableFrom(t))
				.Select(type => (Type: type, Configuration: ((Command)RuntimeHelpers.GetUninitializedObject(type)).CommandConfiguration
					?? throw new InvalidOperationException($"{type.FullName}.CommandConfiguration returned null.")))
				.OrderBy(c => c.Configuration.Order) // stable: then by type name
				.ToArray();
			foreach (var (type, configuration) in commands) {
				foreach (CommandPlacement placement in configuration.Placements) {
					XElement path = Container(paths, placement);
					var (insertBefore, insertAfter) = InsertPosition(configuration, placement);
					int order = placement.Priority ?? configuration.Order;
					if (configuration.SeparatorBefore)
						path.Add(Ordered(new XElement(placement.IsToolBar ? "ToolbarItem" : "MenuItem", new XAttribute("type", "Separator"), new XAttribute("id", ItemId(type, configuration) + ".Separator"),
							string.IsNullOrEmpty(insertBefore) ? null : new XAttribute("insertbefore", insertBefore)), order));
					// The shortcuts go on the first placement only: the key bindings belong to the command, not to each item.
					XElement item = CommandItem(type, configuration, placement.IsToolBar, placement.AddInTreePath,
						withShortcuts: shortcutsWritten.Add(type), insertBefore, insertAfter);
					path.Add(Ordered(Constrain(item, placement.VisibleWhen, "Exclude"), order));
				}
			}
			// Dynamic command anchors: a Builder item at each placement, for which the IDE creates the anchor's commands when
			// the menu opens.
			foreach (Type anchor in contributions.Where(t => typeof(DynamicCommandAnchor).IsAssignableFrom(t))) {
				DynamicCommandAnchorConfiguration configuration = ((DynamicCommandAnchor)RuntimeHelpers.GetUninitializedObject(anchor)).CommandConfiguration
					?? throw new InvalidOperationException($"{anchor.FullName}.CommandConfiguration returned null.");
				if (OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.CreatesMenuItems(anchor) && (metadata == null || !IsInProcess(extensions[0])))
					throw new InvalidOperationException($"{anchor.FullName} overrides CreateMenuItems, which needs an Extension with RequiresInProcessHosting.");
				foreach (CommandPlacement placement in configuration.Placements) {
					if (placement.IsToolBar)
						throw new InvalidOperationException($"{anchor.FullName} is placed on a toolbar ({placement.AddInTreePath}); dynamic command anchors go in menus.");
					XElement menu = Container(paths, placement);
					var (anchorBefore, anchorAfter) = placement.HasInsertPosition ? (placement.InsertBefore, placement.InsertAfter) : DefaultInsertPosition(placement.AddInTreePath);
					if (configuration.SeparatorBefore)
						menu.Add(Ordered(new XElement("MenuItem", new XAttribute("type", "Separator"), new XAttribute("id", anchor.FullName + ".Separator"),
							string.IsNullOrEmpty(anchorBefore) ? null : new XAttribute("insertbefore", anchorBefore)), placement.Priority ?? configuration.Order));
					menu.Add(Ordered(new XElement("MenuItem",
						new XAttribute("id", anchor.FullName!),
						new XAttribute("type", "Builder"),
						new XAttribute("class", anchor.FullName!),
						string.IsNullOrEmpty(anchorBefore) ? null : new XAttribute("insertbefore", anchorBefore),
						string.IsNullOrEmpty(anchorAfter) ? null : new XAttribute("insertafter", anchorAfter)), placement.Priority ?? configuration.Order));
				}
			}
			// [Contribution] static MenuConfiguration and ToolbarConfiguration properties: menus and toolbars that list their
			// children in order, as in VisualStudio.Extensibility.
			AddMenusAndToolbars(assembly, commands, paths, shortcutsWritten);
			// Commands to run at startup (always, or when nothing is loaded): Class codons, which the IDE creates through the
			// same extension command factory as menu items.
			foreach (var (startupPath, runs) in new (string, Func<CommandConfiguration, bool>)[] {
				(StartupPath, c => c.RunAtStartup),
				(NothingLoadedPath, c => c.RunWhenNothingIsLoaded),
			}) {
				XElement? startup = null;
				foreach (Type type in contributions.Where(t => typeof(Command).IsAssignableFrom(t))) {
					var command = (Command)RuntimeHelpers.GetUninitializedObject(type);
					if (command.CommandConfiguration is not { } configuration || !runs(configuration))
						continue;
					startup ??= new XElement("Path", new XAttribute("name", startupPath));
					startup.Add(new XElement("Class", new XAttribute("id", type.FullName!), new XAttribute("class", type.FullName!)));
				}
				// Text view listeners and language server providers are activated at startup too: the IDE's factory
				// subscribes or starts them instead of running them.
				if (startupPath == StartupPath)
					foreach (Type type in contributions.Where(Hosting.ExtensibilityHosting.IsActivatedAtStartup)) {
						startup ??= new XElement("Path", new XAttribute("name", startupPath));
						startup.Add(new XElement("Class", new XAttribute("id", type.FullName!), new XAttribute("class", type.FullName!)));
					}
				if (startup != null)
					paths.Add((startupPath, startup));
			}
			// Tool windows become pads; the IDE creates their content through its extension pad hook.
			// Document editors become display bindings for their extensions; the IDE opens the file in one through its
			// extension display binding hook, which renders the editor like a document window.
			Type[] editors = contributions.Where(t => typeof(Documents.DocumentEditor).IsAssignableFrom(t)).ToArray();
			if (editors.Length > 0) {
				var bindings = new XElement("Path", new XAttribute("name", DisplayBindingsPath));
				foreach (Type type in editors) {
					var editor = (Documents.DocumentEditor)RuntimeHelpers.GetUninitializedObject(type);
					Documents.DocumentEditorConfiguration configuration = editor.DocumentEditorConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.DocumentEditorConfiguration returned null.");
					bool anyFile = configuration.Extensions.Contains(Documents.DocumentEditorConfiguration.AnyFile);
					if (anyFile && configuration.FileNamePattern == null && !configuration.Secondary && configuration.IsDefault)
						throw new InvalidOperationException($"{type.FullName} would be the default editor of every file: give it IsDefault = false, or a FileNamePattern.");
					if (configuration.UsesStreams && !(metadata != null && IsInProcess(extensions[0])))
						throw new InvalidOperationException($"{type.FullName} uses streams, which needs an Extension with RequiresInProcessHosting.");
					var binding = new XElement("DisplayBinding",
						new XAttribute("id", type.FullName!),
						new XAttribute("title", configuration.DisplayName),
						new XAttribute("class", type.FullName!));
					if (configuration.Secondary) {
						// A view beside the file's own editor: the IDE attaches every matching secondary binding.
						binding.Add(new XAttribute("type", "Secondary"));
					} else if (configuration.IsDefault) {
						// Ahead of the text editor, which takes any file: the extension's editor is the default for its files.
						binding.Add(new XAttribute("insertbefore", "Text"));
					}
					binding.Add(new XAttribute("fileNamePattern", configuration.FileNamePattern ?? (anyFile ? "." : null)
						?? @"\.(" + string.Join("|", configuration.Extensions.Select(e => System.Text.RegularExpressions.Regex.Escape(e.Substring(1)))) + ")$"));
					bindings.Add(binding);
				}
				paths.Add((DisplayBindingsPath, bindings));
			}
			// Text view extensions become TextEditorExtension codons; the IDE attaches each through its doozer's adapter.
			Type[] viewExtensions = contributions.Where(t => typeof(Editor.TextViewExtension).IsAssignableFrom(t)).ToArray();
			// Margin providers too, marked with their container: the IDE renders their content as a tool window's.
			Type[] margins = contributions.Where(t => typeof(Editor.TextViewMarginProvider).IsAssignableFrom(t)).ToArray();
			// And tagger providers, marked tagger="true": the IDE asks them for marker tags.
			Type[] taggers = contributions.Where(t => typeof(Editor.TextViewTaggerProvider).IsAssignableFrom(t)).ToArray();
			// And CodeLens providers, marked codeLens="true" with their priority: the IDE shows their lenses.
			Type[] codeLensProviders = contributions.Where(t => typeof(Editor.ICodeLensProvider).IsAssignableFrom(t)).ToArray();
			foreach (Type type in codeLensProviders) {
				if (!typeof(ExtensionPart).IsAssignableFrom(type))
					throw new InvalidOperationException($"{type.FullName} implements ICodeLensProvider but is not an ExtensionPart.");
			}
			if (viewExtensions.Length > 0 || margins.Length > 0 || taggers.Length > 0 || codeLensProviders.Length > 0) {
				if (viewExtensions.Length > 0 && (metadata == null || !IsInProcess(extensions[0])))
					throw new InvalidOperationException($"{assemblyName} contributes text view extensions ({string.Join(", ", viewExtensions.Select(t => t.FullName))}), which need an Extension with RequiresInProcessHosting.");
				var editorExtensionPath = new XElement("Path", new XAttribute("name", TextEditorExtensionsPath));
				foreach (Type type in viewExtensions) {
					var extension = (Editor.TextViewExtension)RuntimeHelpers.GetUninitializedObject(type);
					Editor.TextViewExtensionConfiguration configuration = extension.TextViewExtensionConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.TextViewExtensionConfiguration returned null.");
					editorExtensionPath.Add(TextEditorExtension(type, configuration.Extensions, configuration.AppliesTo));
				}
				foreach (Type type in margins) {
					var margin = (Editor.TextViewMarginProvider)RuntimeHelpers.GetUninitializedObject(type);
					Editor.TextViewMarginProviderConfiguration configuration = margin.TextViewMarginProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.TextViewMarginProviderConfiguration returned null.");
					XElement codon = TextEditorExtension(type, Array.Empty<string>(), configuration.AppliesTo);
					codon.Add(new XAttribute("margin", configuration.MarginContainer.ToString()));
					if (configuration.Before.Count > 0)
						codon.Add(new XAttribute("marginBefore", string.Join(";", configuration.Before.Select(p => p.Name))));
					if (configuration.After.Count > 0)
						codon.Add(new XAttribute("marginAfter", string.Join(";", configuration.After.Select(p => p.Name))));
					if (configuration.GridUnitType == Editor.TextViewMarginGridUnitType.Pixel) {
						if (!(configuration.GridCellLength > 0) || double.IsInfinity(configuration.GridCellLength))
							throw new InvalidOperationException($"{type.FullName}: a Pixel margin needs a positive, finite GridCellLength.");
						codon.Add(new XAttribute("marginLength", configuration.GridCellLength.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
					} else if (configuration.GridUnitType == Editor.TextViewMarginGridUnitType.Star) {
						if (!(configuration.GridCellLength > 0) || double.IsInfinity(configuration.GridCellLength))
							throw new InvalidOperationException($"{type.FullName}: a Star margin needs a positive, finite GridCellLength.");
						codon.Add(new XAttribute("marginStar", configuration.GridCellLength.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
					}
					editorExtensionPath.Add(codon);
				}
				foreach (Type type in taggers) {
					var tagger = (Editor.TextViewTaggerProvider)RuntimeHelpers.GetUninitializedObject(type);
					Editor.TextViewTaggerProviderConfiguration configuration = tagger.TextViewTaggerProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.TextViewTaggerProviderConfiguration returned null.");
					XElement codon = TextEditorExtension(type, Array.Empty<string>(), configuration.AppliesTo);
					codon.Add(new XAttribute("tagger", "true"));
					editorExtensionPath.Add(codon);
				}
				foreach (Type type in codeLensProviders) {
					object instance = RuntimeHelpers.GetUninitializedObject(type);
					Editor.CodeLensProviderConfiguration configuration = ((Editor.ICodeLensProvider)instance).CodeLensProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.CodeLensProviderConfiguration returned null.");
					// The documents it applies to, as for a text view listener: ITextViewExtensionConfigurationProvider.
					Editor.TextViewExtensionConfiguration documents = (instance as Editor.ITextViewExtensionConfigurationProvider)?.TextViewExtensionConfiguration
						?? new Editor.TextViewExtensionConfiguration();
					XElement codon = TextEditorExtension(type, documents.Extensions, documents.AppliesTo);
					codon.Add(new XAttribute("codeLens", "true"));
					if (configuration.Priority != 0)
						codon.Add(new XAttribute("priority", configuration.Priority.ToString(System.Globalization.CultureInfo.InvariantCulture)));
					if (configuration.CreateWhenVisible)
						codon.Add(new XAttribute("createWhenVisible", "true"));
					editorExtensionPath.Add(codon);
				}
				paths.Add((TextEditorExtensionsPath, editorExtensionPath));
			}
			// Completion sources become CodeCompletionBinding codons marked completionSource="true", and quick info sources
			// QuickInfoSource codons before the tooltips of the document's language: the IDE asks both asynchronously.
			Type[] completionSources = contributions.Where(t => typeof(Editor.CompletionSource).IsAssignableFrom(t)).ToArray();
			if (completionSources.Length > 0) {
				var sources = new XElement("Path", new XAttribute("name", CodeCompletionPath));
				foreach (Type type in completionSources) {
					Editor.CompletionSourceConfiguration configuration = ((Editor.CompletionSource)RuntimeHelpers.GetUninitializedObject(type)).CompletionSourceConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.CompletionSourceConfiguration returned null.");
					XElement codon = TextEditorExtension(type, Array.Empty<string>(), configuration.AppliesTo);
					codon.Name = "CodeCompletionBinding";
					codon.Add(new XAttribute("completionSource", "true"));
					if (!string.IsNullOrEmpty(configuration.TriggerCharacters))
						codon.Add(new XAttribute("triggerCharacters", configuration.TriggerCharacters));
					if (configuration.TriggersOnWords)
						codon.Add(new XAttribute("triggersOnWords", "true"));
					sources.Add(codon);
				}
				paths.Add((CodeCompletionPath, sources));
			}
			Type[] quickInfoSources = contributions.Where(t => typeof(Editor.QuickInfoSource).IsAssignableFrom(t)).ToArray();
			if (quickInfoSources.Length > 0) {
				var sources = new XElement("Path", new XAttribute("name", TextEditorToolTipsPath));
				foreach (Type type in quickInfoSources) {
					Editor.QuickInfoSourceConfiguration configuration = ((Editor.QuickInfoSource)RuntimeHelpers.GetUninitializedObject(type)).QuickInfoSourceConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.QuickInfoSourceConfiguration returned null.");
					XElement codon = TextEditorExtension(type, Array.Empty<string>(), configuration.AppliesTo);
					codon.Name = "QuickInfoSource";
					codon.Add(new XAttribute("insertbefore", LanguageToolTipsId));
					sources.Add(codon);
				}
				paths.Add((TextEditorToolTipsPath, sources));
			}
			Type[] inlineCompletionSources = contributions.Where(t => typeof(Editor.InlineCompletionSource).IsAssignableFrom(t)).ToArray();
			if (inlineCompletionSources.Length > 0) {
				var sources = new XElement("Path", new XAttribute("name", InlineCompletionSourcesPath));
				foreach (Type type in inlineCompletionSources) {
					Editor.InlineCompletionSourceConfiguration configuration = ((Editor.InlineCompletionSource)RuntimeHelpers.GetUninitializedObject(type)).InlineCompletionSourceConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.InlineCompletionSourceConfiguration returned null.");
					XElement codon = TextEditorExtension(type, Array.Empty<string>(), configuration.AppliesTo);
					codon.Name = "InlineCompletionSource";
					codon.Add(new XAttribute("displayName", configuration.DisplayName));
					sources.Add(codon);
				}
				paths.Add((InlineCompletionSourcesPath, sources));
			}
			// Custom tools become CustomTool codons under their generator name; the IDE runs them through its extension
			// custom tool hook.
			Type[] customTools = contributions.Where(t => typeof(Workspaces.CustomTool).IsAssignableFrom(t)).ToArray();
			if (customTools.Length > 0) {
				var tools = new XElement("Path", new XAttribute("name", CustomToolsPath));
				foreach (Type type in customTools) {
					var tool = (Workspaces.CustomTool)RuntimeHelpers.GetUninitializedObject(type);
					Workspaces.CustomToolConfiguration configuration = tool.CustomToolConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.CustomToolConfiguration returned null.");
					var codon = new XElement("CustomTool",
						new XAttribute("id", configuration.Name),
						new XAttribute("class", type.FullName!));
					if (configuration.DefaultForNewFiles) {
						if (configuration.Extensions.Count == 0)
							throw new InvalidOperationException($"{type.FullName}: a custom tool that is the default for new files needs extensions.");
						codon.Add(new XAttribute("defaultForNewFiles", "true"));
					}
					if (configuration.Extensions.Count > 0)
						codon.Add(new XAttribute("fileNamePattern", @"\.(" + string.Join("|", configuration.Extensions.Select(e => System.Text.RegularExpressions.Regex.Escape(e.Substring(1)))) + ")$"));
					tools.Add(codon);
				}
				paths.Add((CustomToolsPath, tools));
			}
			Type[] projectLaunchers = contributions.Where(t => typeof(Workspaces.ProjectLauncher).IsAssignableFrom(t)).ToArray();
			if (projectLaunchers.Length > 0) {
				var launchers = new XElement("Path", new XAttribute("name", ProjectLaunchersPath));
				foreach (Type type in projectLaunchers) {
					Workspaces.ProjectLauncherConfiguration configuration = ((Workspaces.ProjectLauncher)RuntimeHelpers.GetUninitializedObject(type)).ProjectLauncherConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.ProjectLauncherConfiguration returned null.");
					var launcher = new XElement("ProjectLauncher", new XAttribute("id", type.FullName!), new XAttribute("class", type.FullName!));
					if (configuration.PackagesOrSdks.Count > 0)
						launcher.Add(new XAttribute("packagesOrSdks", string.Join(";", configuration.PackagesOrSdks)));
					if (configuration.LaunchProfileCommandNames.Count > 0)
						launcher.Add(new XAttribute("launchProfiles", string.Join(";", configuration.LaunchProfileCommandNames)));
					launchers.Add(launcher);
				}
				paths.Add((ProjectLaunchersPath, launchers));
			}
			Type[] testProviders = contributions.Where(t => typeof(Testing.TestProvider).IsAssignableFrom(t)).ToArray();
			if (testProviders.Length > 0) {
				var providers = new XElement("Path", new XAttribute("name", TestProvidersPath));
				foreach (Type type in testProviders) {
					Testing.TestProviderConfiguration configuration = ((Testing.TestProvider)RuntimeHelpers.GetUninitializedObject(type)).TestProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.TestProviderConfiguration returned null.");
					providers.Add(new XElement("TestProvider",
						new XAttribute("id", type.FullName!),
						new XAttribute("class", type.FullName!),
						new XAttribute("displayName", configuration.DisplayName),
						new XAttribute("projectExtensions", string.Join(";", configuration.ProjectExtensions)),
						new XAttribute("folderMarkers", string.Join(";", configuration.FolderMarkers))));
				}
				paths.Add((TestProvidersPath, providers));
			}
			Type[] debugProviders = contributions.Where(t => typeof(Shell.DebugConfigurationProvider).IsAssignableFrom(t)).ToArray();
			if (debugProviders.Length > 0) {
				var providers = new XElement("Path", new XAttribute("name", DebugConfigurationProvidersPath));
				foreach (Type type in debugProviders) {
					Shell.DebugConfigurationProviderConfiguration configuration = ((Shell.DebugConfigurationProvider)RuntimeHelpers.GetUninitializedObject(type)).DebugConfigurationProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.DebugConfigurationProviderConfiguration returned null.");
					providers.Add(new XElement("DebugConfigurationProvider",
						new XAttribute("id", type.FullName!),
						new XAttribute("class", type.FullName!),
						new XAttribute("types", string.Join(";", configuration.Types))));
				}
				paths.Add((DebugConfigurationProvidersPath, providers));
			}
			Type[] fileRunners = contributions.Where(t => typeof(Shell.FileRunner).IsAssignableFrom(t)).ToArray();
			if (fileRunners.Length > 0) {
				var runners = new XElement("Path", new XAttribute("name", FileRunnersPath));
				foreach (Type type in fileRunners) {
					Shell.FileRunnerConfiguration configuration = ((Shell.FileRunner)RuntimeHelpers.GetUninitializedObject(type)).FileRunnerConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.FileRunnerConfiguration returned null.");
					runners.Add(new XElement("FileRunner",
						new XAttribute("id", type.FullName!),
						new XAttribute("class", type.FullName!),
						new XAttribute("extensions", string.Join(";", configuration.Extensions))));
				}
				paths.Add((FileRunnersPath, runners));
			}
			Type[] toolWindows = contributions.Where(t => typeof(ToolWindows.ToolWindow).IsAssignableFrom(t)
				&& !typeof(Documents.DocumentEditor).IsAssignableFrom(t) && !typeof(Settings.OptionsPage).IsAssignableFrom(t)).ToArray();
			if (toolWindows.Length > 0) {
				var pads = new XElement("Path", new XAttribute("name", "/SharpDevelop/Workbench/Pads"));
				var documents = new XElement("Path", new XAttribute("name", DocumentWindowsPath));
				foreach (Type type in toolWindows) {
					var window = (ToolWindows.ToolWindow)RuntimeHelpers.GetUninitializedObject(type);
					ToolWindows.ToolWindowConfiguration configuration = window.ToolWindowConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.ToolWindowConfiguration returned null.");
					if (configuration.Placement == ToolWindows.ToolWindowPlacement.DocumentWell) {
						// Not a pad: the IDE opens it as a view in the document area when it is shown.
						documents.Add(new XElement("DocumentWindow",
							new XAttribute("id", type.FullName!),
							new XAttribute("title", configuration.Title),
							new XAttribute("class", type.FullName!)));
						continue;
					}
					if (string.IsNullOrEmpty(configuration.Title))
						throw new InvalidOperationException($"{type.FullName}.ToolWindowConfiguration has no Title.");
					if (string.IsNullOrWhiteSpace(configuration.Category))
						throw new InvalidOperationException($"{type.FullName}.ToolWindowConfiguration has no Category.");
					// Enum.Parse of PadDescriptor accepts the flags form; a floating pad docks on its side when re-docked, and a
					// pad docked beside another one falls back to its side when that one is not shown.
					string? dockedTo = configuration.Placement.DockedToWindow is Guid target ? DockTargetPad(target, toolWindows, type) : null;
					string side = configuration.DockDirection?.ToString()
						?? (configuration.Placement == ToolWindows.ToolWindowPlacement.Floating || dockedTo != null ? "Right" : configuration.Placement.ToString());
					string position = side + (configuration.Placement == ToolWindows.ToolWindowPlacement.Floating ? ", Floating" : "")
						+ (configuration.AllowAutoCreation ? "" : ", Hidden");
					var pad = new XElement("Pad",
						new XAttribute("id", type.FullName!),
						new XAttribute("category", configuration.Category),
						new XAttribute("title", configuration.Title),
						configuration.Icon is { Name.Length: > 0 } padIcon ? new XAttribute("icon", padIcon.Name) : null,
						new XAttribute("class", type.FullName!),
						new XAttribute("defaultPosition", position),
						dockedTo == null ? null : new XAttribute("dockedTo", dockedTo),
						// The pad is always built; the workbench shows and hides it as its conditions change.
						configuration.VisibleWhen is null ? null : new XAttribute("visibleWhen", "dynamic"));
					pads.Add(Constrain(pad, configuration.VisibleWhen, "Exclude"));
				}
				if (pads.HasElements)
					paths.Add(("/SharpDevelop/Workbench/Pads", pads));
				if (documents.HasElements)
					paths.Add((DocumentWindowsPath, documents));
			}
			// Debugger visualizers: the debugger lists them beside values of their target types.
			Type[] visualizers = contributions.Where(t => typeof(DebuggerVisualizers.DebuggerVisualizerProvider).IsAssignableFrom(t)).ToArray();
			if (visualizers.Length > 0) {
				var path = new XElement("Path", new XAttribute("name", DebuggerVisualizersPath));
				foreach (Type type in visualizers) {
					var provider = (DebuggerVisualizers.DebuggerVisualizerProvider)RuntimeHelpers.GetUninitializedObject(type);
					DebuggerVisualizers.DebuggerVisualizerProviderConfiguration configuration = provider.DebuggerVisualizerProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.DebuggerVisualizerProviderConfiguration returned null.");
					path.Add(new XElement("DebuggerVisualizer",
						new XAttribute("id", type.FullName!),
						new XAttribute("class", type.FullName!),
						new XAttribute("label", configuration.VisualizerDisplayName),
						new XAttribute("targetTypes", string.Join(";", configuration.TargetTypes)),
						configuration.Style == DebuggerVisualizers.VisualizerStyle.ModalDialog ? new XAttribute("style", "ModalDialog") : null,
						configuration.VisualizerObjectSourceType is { } objectSource ? new XAttribute("objectSource", objectSource.Type) : null));
				}
				paths.Add((DebuggerVisualizersPath, path));
			}
			PropertyInfo[] staticContributions = GetLoadableTypes(assembly)
				.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
				.Where(p => p.IsDefined(typeof(ContributionAttribute), inherit: false))
				.OrderBy(p => p.DeclaringType!.FullName, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal)
				.ToArray();
			// [Contribution] static FileType properties: file dialog filters, project browser icons and syntax highlighting.
			Documents.FileType[] fileTypes = staticContributions
				.Where(p => p.PropertyType == typeof(Documents.FileType))
				.Select(p => (Documents.FileType?)p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			if (fileTypes.Length > 0) {
				var duplicate = fileTypes.GroupBy(f => f.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
				if (duplicate != null)
					throw new InvalidOperationException($"File type id {duplicate.Key} is declared more than once.");
				var filters = new XElement("Path", new XAttribute("name", FileFilterPath));
				var icons = new XElement("Path", new XAttribute("name", FileIconsPath));
				var completion = new XElement("Path", new XAttribute("name", CodeCompletionPath));
				var editorExtensions = new XElement("Path", new XAttribute("name", TextEditorExtensionsPath));
				var parsers = new XElement("Path", new XAttribute("name", ParsersPath));
				var textMate = new XElement("Path", new XAttribute("name", TextMateLanguagesPath));
				foreach (Documents.FileType fileType in fileTypes) {
					if (fileType.FileNamePatterns == null || fileType.FileNamePatterns.Any(string.IsNullOrWhiteSpace))
						throw new InvalidOperationException($"File type {fileType.Id} has an empty file name pattern.");
					// The globs as one regular expression over the file's full path, as the text view codons carry them.
					XAttribute? NamePattern() => fileType.FileNamePatterns.Count == 0 ? null : new XAttribute("fileNamePattern",
						string.Join("|", fileType.FileNamePatterns.Select(glob => Editor.DocumentFilter.FromGlobPattern(glob).FileNamePattern)));
					if (fileType.TextMateLanguage != null) {
						if (string.IsNullOrWhiteSpace(fileType.TextMateLanguage))
							throw new InvalidOperationException($"File type {fileType.Id} has an empty TextMate language.");
						textMate.Add(new XElement("TextMateLanguage",
							new XAttribute("id", fileType.Id),
							new XAttribute("language", fileType.TextMateLanguage),
							new XAttribute("extensions", string.Join(";", fileType.Extensions)),
							NamePattern()));
					}
					string patterns = string.Join(";", fileType.Extensions.Select(e => "*" + e));
					var filter = new XElement("FileFilter",
						new XAttribute("id", fileType.Id),
						new XAttribute("insertbefore", "AllFiles"),
						new XAttribute("name", $"{fileType.DisplayName} ({patterns})"),
						new XAttribute("extensions", patterns));
					if (!string.IsNullOrEmpty(fileType.MimeType))
						filter.Add(new XAttribute("mimeType", fileType.MimeType));
					if (fileType.InFileDialogs)
						filters.Add(filter);
					if (fileType.Icon is { Name.Length: > 0 } fileIcon)
						icons.Add(new XElement("Icon",
							new XAttribute("id", fileType.Id + ".Icon"),
							new XAttribute("extensions", string.Join(";", fileType.Extensions)),
							new XAttribute("resource", fileIcon.Name)));
					if (fileType.UsesRoslyn) {
						if (fileType.UsesLanguageServer)
							throw new InvalidOperationException($"File type {fileType.Id} uses both Roslyn and a language server.");
						// The IDE's Roslyn workspace, as the legacy C# and VB bindings wired it.
						string served = string.Join(";", fileType.Extensions);
						parsers.Add(new XElement("Parser",
							new XAttribute("id", fileType.Id + ".Roslyn"),
							new XAttribute("supportedfilenamepattern", "(" + string.Join("|", fileType.Extensions.Select(e => System.Text.RegularExpressions.Regex.Escape(e))) + ")$"),
							new XAttribute("class", "ICSharpCode.SharpDevelop.Roslyn.RoslynParser")));
						completion.Add(new XElement("CodeCompletionBinding",
							new XAttribute("id", fileType.Id + ".Roslyn"),
							new XAttribute("extensions", served),
							new XAttribute("class", "ICSharpCode.SharpDevelop.Roslyn.RoslynCodeCompletionBinding")));
						editorExtensions.Add(new XElement("TextEditorExtension",
							new XAttribute("id", fileType.Id + ".CodeActions"),
							new XAttribute("class", "ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceContextActionsExtension"),
							new XAttribute("extensions", served)));
					}
					if (fileType.UsesLanguageServer) {
						// The IDE's shared LSP client, as the legacy language add-ins wired it.
						string served = string.Join(";", fileType.Extensions);
						var binding = new XElement("CodeCompletionBinding",
							new XAttribute("id", fileType.Id + ".LanguageServer"),
							new XAttribute("extensions", served),
							NamePattern(),
							new XAttribute("class", "ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCodeCompletionBinding"));
						if (fileType.CompletionTriggerCharacters != null)
							binding.Add(new XAttribute("triggerCharacters", fileType.CompletionTriggerCharacters));
						completion.Add(binding);
						editorExtensions.Add(new XElement("TextEditorExtension",
							new XAttribute("id", fileType.Id + ".CodeActions"),
							new XAttribute("class", "ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceContextActionsExtension"),
							new XAttribute("extensions", served),
							NamePattern()));
						if (fileType.UsesLanguageServerOutline)
							editorExtensions.Add(new XElement("TextEditorExtension",
								new XAttribute("id", fileType.Id + ".Outline"),
								new XAttribute("class", "ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceOutlineExtension"),
								new XAttribute("extensions", served),
								NamePattern()));
					}
				}
				foreach (XElement path in new[] { filters, icons, completion, textMate, editorExtensions, parsers }.Where(p => p.HasElements))
					paths.Add(((string)path.Attribute("name")!, path));
				// The language-server codons name IDE classes, which AddIn.FindType looks for only in the add-in's own imports.
				if (completion.HasElements)
					addIn.Element("Runtime")!.Add(new XElement("Import", new XAttribute("assembly", ":ICSharpCode.SharpDevelop")));
			}
			// [Contribution] static Templates properties: dotnet new template folders the IDE installs into its template engine.
			Documents.Templates[] templates = staticContributions
				.Where(p => p.PropertyType == typeof(Documents.Templates))
				.Select(p => (Documents.Templates?)p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			if (templates.Length > 0) {
				var duplicate = templates.GroupBy(t => t.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
				if (duplicate != null)
					throw new InvalidOperationException($"Templates id {duplicate.Key} is declared more than once.");
				var templateFiles = new XElement("Path", new XAttribute("name", TemplatesPath));
				foreach (Documents.Templates template in templates)
					templateFiles.Add(new XElement("Template",
						new XAttribute("id", template.Id),
						new XAttribute("path", template.Folder)));
				paths.Add((TemplatesPath, templateFiles));
			}
			// [Contribution] static Designer properties: a design tab beside the file's editor, drawn by the shared design
			// canvas, whose content comes from the designer's host process. The codon names the canvas add-in's generic
			// binding and carries the declaration, so none of the extension's code runs to open the tab.
			Designers.Designer[] designers = staticContributions
				.Where(p => p.PropertyType == typeof(Designers.Designer))
				.Select(p => (Designers.Designer?)p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			if (designers.Length > 0) {
				var duplicate = designers.GroupBy(d => d.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
				if (duplicate != null)
					throw new InvalidOperationException($"Designer id {duplicate.Key} is declared more than once.");
				XElement? bindings = paths.FirstOrDefault(p => p.Path == DisplayBindingsPath).Element;
				if (bindings == null) {
					bindings = new XElement("Path", new XAttribute("name", DisplayBindingsPath));
					paths.Add((DisplayBindingsPath, bindings));
				}
				foreach (Designers.Designer designer in designers)
					bindings.Add(DesignerBinding(designer, metadata != null && IsInProcess(extensions[0])));
				// The binding class lives in the canvas add-in; AddIn.FindType looks for it only in the add-in's own imports.
				addInImports = (addInImports ?? Array.Empty<string>())
					.Where(i => !string.Equals(i, DesignerCanvasImport, StringComparison.OrdinalIgnoreCase))
					.Append(DesignerCanvasImport).ToArray();
			}
			// [Contribution] static HostContribution properties: classes of the IDE's own model at a known extension point,
			// in-process only; conditions become native conditions evaluated for the project concerned.
			object[] serviceOrHostContributions = staticContributions
				.Where(p => p.PropertyType == typeof(HostContribution) || p.PropertyType == typeof(BrokeredServiceConfiguration))
				.Select(p => p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			HostContribution[] hostContributions = serviceOrHostContributions
				.Select(c => c as HostContribution ?? ((BrokeredServiceConfiguration)c).HostContribution)
				.OfType<HostContribution>()
				.ToArray();
			// Services shared between processes, from any extension: the IDE finds them by name and version.
			BrokeredServiceConfiguration[] sharedServices = serviceOrHostContributions.OfType<BrokeredServiceConfiguration>().Where(s => s.Name != null).ToArray();
			if (sharedServices.Length > 0) {
				var servicesPath = new XElement("Path", new XAttribute("name", BrokeredServicesPath));
				foreach (BrokeredServiceConfiguration service in sharedServices) {
					if (service.ImplementationType.Assembly != assembly)
						throw new InvalidOperationException($"The service {service.Name} is implemented by {service.ImplementationType.FullName}, which is not in {assemblyName}.");
					if (sharedServices.Any(s => s != service && s.Name == service.Name && s.Version == service.Version))
						throw new InvalidOperationException($"{assemblyName} shares the service {service.Name} {service.Version} twice.");
					servicesPath.Add(new XElement("BrokeredService",
						new XAttribute("id", service.Name + "." + service.Version),
						new XAttribute("name", service.Name!),
						new XAttribute("version", service.Version!.ToString()),
						new XAttribute("contract", service.Contract.FullName!),
						new XAttribute("class", service.ImplementationType.FullName!)));
				}
				paths.Add((BrokeredServicesPath, servicesPath));
			}
			if (hostContributions.Length > 0) {
				if (metadata == null || !IsInProcess(extensions[0]))
					throw new InvalidOperationException($"{assemblyName} contributes host classes ({string.Join(", ", hostContributions.Select(h => h.Type.FullName))}), which need an Extension with RequiresInProcessHosting.");
				foreach (HostContribution contribution in hostContributions) {
					if (contribution.Kind is not (HostContributionKind.HostCommand or HostContributionKind.RoutedCommand) && contribution.Type.Assembly != assembly)
						throw new InvalidOperationException($"Host contribution {contribution.Type.FullName} is not in {assemblyName}.");
				}
				// Toolbar controls join their toolbar's <Path>, among the commands placed on it.
				foreach (HostContribution contribution in hostContributions.Where(h => h.Kind == HostContributionKind.ToolBarControl)) {
					string id = contribution.Id ?? contribution.Type.FullName!;
					if (contribution.SeparatorBefore)
						Container(paths, contribution.ToolBar!).Add(Ordered(new XElement("ToolbarItem",
							new XAttribute("id", id + ".Separator"),
							new XAttribute("type", "Separator"),
							string.IsNullOrEmpty(contribution.InsertBefore) ? null : new XAttribute("insertbefore", contribution.InsertBefore),
							string.IsNullOrEmpty(contribution.InsertAfter) ? null : new XAttribute("insertafter", contribution.InsertAfter)), contribution.Order));
					var item = new XElement("ToolbarItem",
						new XAttribute("id", id),
						new XAttribute("type", "Custom"),
						new XAttribute("class", contribution.Type.FullName!));
					if (!string.IsNullOrEmpty(contribution.InsertBefore))
						item.Add(new XAttribute("insertbefore", contribution.InsertBefore));
					if (!string.IsNullOrEmpty(contribution.InsertAfter))
						item.Add(new XAttribute("insertafter", contribution.InsertAfter));
					Container(paths, contribution.ToolBar!).Add(Ordered(item, contribution.Order));
				}
				// Menu items of the IDE's own model join their menu's <Path> (or submenu) among the commands placed there.
				foreach (HostContribution contribution in hostContributions.Where(h => h.Kind is HostContributionKind.HostCommand
					or HostContributionKind.RoutedCommand)) {
					string id = contribution.Id ?? contribution.Kind switch {
						HostContributionKind.RoutedCommand => contribution.Type.FullName + "." + contribution.CommandName,
						_ => typeof(HostCommand).FullName + "." + contribution.Command,
					};
					XElement menu = Container(paths, contribution.Menu!);
					bool toolBar = contribution.Menu!.IsToolBar;
					string itemName = toolBar ? "ToolbarItem" : "MenuItem";
					if (contribution.SeparatorBefore)
						menu.Add(Ordered(new XElement(itemName, new XAttribute("type", "Separator"), new XAttribute("id", id + ".Separator"),
							string.IsNullOrEmpty(contribution.InsertBefore) ? null : new XAttribute("insertbefore", contribution.InsertBefore)), contribution.Order));
					XElement item = contribution.Kind switch {
						HostContributionKind.RoutedCommand => new XElement("MenuItem",
							new XAttribute("id", id),
							new XAttribute("label", contribution.DisplayName!),
							contribution.Icon is { Name.Length: > 0 } padIcon ? new XAttribute("icon", padIcon.Name) : null,
							new XAttribute("command", contribution.Type.FullName + "." + contribution.CommandName)),
						_ => HostCommandItem(id, contribution.Command),
					};
					if (!string.IsNullOrEmpty(contribution.InsertBefore))
						item.Add(new XAttribute("insertbefore", contribution.InsertBefore));
					if (!string.IsNullOrEmpty(contribution.InsertAfter))
						item.Add(new XAttribute("insertafter", contribution.InsertAfter));
					if (contribution.Shortcut != null)
						item.Add(new XAttribute("shortcut", contribution.Shortcut.ToString()));
					menu.Add(Ordered(Constrain(item, contribution.When, "Disable"), contribution.Order));
				}
				foreach (var group in hostContributions.Where(h => h.Kind is not (HostContributionKind.ToolBarControl
					or HostContributionKind.HostCommand or HostContributionKind.RoutedCommand)).GroupBy(HostContributionPath)) {
					string pathName = group.Key;
					// Joins the <Path> other contributions already opened (document editors' display bindings, file types' completion).
					XElement? path = paths.FirstOrDefault(p => p.Path == pathName).Element;
					bool opened = path is null;
					path ??= new XElement("Path", new XAttribute("name", pathName));
					foreach (HostContribution contribution in group) {
						string id = contribution.Id ?? contribution.Type.FullName!;
						XElement item = contribution.Kind switch {
							HostContributionKind.ProjectOptionsPanel or HostContributionKind.OptionsPanel => new XElement("OptionPanel",
								new XAttribute("id", id),
								new XAttribute("label", contribution.DisplayName!),
								new XAttribute("class", contribution.Type.FullName!)),
							HostContributionKind.LanguageBinding => new XElement("LanguageBinding",
								new XAttribute("id", id),
								new XAttribute("class", contribution.Type.FullName!),
								new XAttribute("extensions", string.Join(";", contribution.Extensions))),
							HostContributionKind.DisplayBinding => new XElement("DisplayBinding",
								new XAttribute("id", id),
								contribution.Secondary ? new XAttribute("type", "Secondary") : null,
								new XAttribute("class", contribution.Type.FullName!),
								new XAttribute("fileNamePattern", contribution.FileNamePattern!),
								contribution.DisplayName is { Length: > 0 } title ? new XAttribute("title", title) : null),
							HostContributionKind.TextEditorExtension => new XElement("TextEditorExtension",
								new XAttribute("id", id),
								new XAttribute("class", contribution.Type.FullName!),
								new XAttribute("extensions", string.Join(";", contribution.Extensions))),
							HostContributionKind.ProjectTemplateCommand => new XElement("Class",
								new XAttribute("id", contribution.TemplateCommandPath!.Substring(contribution.TemplateCommandPath.LastIndexOf('/') + 1)),
								new XAttribute("class", contribution.Type.FullName!)),
							HostContributionKind.EmbeddedTemplates => new XElement("TemplateFile",
								new XAttribute("id", contribution.TemplatesResourceNamespace!),
								new XAttribute("resourceNamespace", contribution.TemplatesResourceNamespace!)),
							HostContributionKind.Parser => new XElement("Parser",
								new XAttribute("id", id),
								new XAttribute("supportedfilenamepattern", contribution.FileNamePattern!),
								new XAttribute("class", contribution.Type.FullName!)),
							// Without extensions the binding is asked in every file (CodeCompletionBindingDoozer).
							HostContributionKind.CodeCompletionBinding => new XElement("CodeCompletionBinding",
								new XAttribute("id", id),
								contribution.Extensions.Count == 0 ? null : new XAttribute("extensions", string.Join(";", contribution.Extensions)),
								new XAttribute("class", contribution.Type.FullName!)),
							HostContributionKind.Pad => new XElement("Pad",
								new XAttribute("id", id),
								new XAttribute("category", contribution.Category!),
								new XAttribute("title", contribution.DisplayName!),
								contribution.Icon is { Name.Length: > 0 } icon ? new XAttribute("icon", icon.Name) : null,
								new XAttribute("class", contribution.Type.FullName!),
								contribution.Shortcut is { } shortcut ? new XAttribute("shortcut", shortcut.ToString()) : null,
								contribution.ToolPane is { } toolPane ? new XAttribute("toolPane", toolPane.FullName!) : null,
								new XAttribute("defaultPosition", contribution.Placement == ToolWindows.ToolWindowPlacement.Floating ? "Right, Floating"
									: contribution.Placement + (contribution.Hidden ? ", Hidden" : ""))),
							// The IDE's ServiceDoozer registers the class under the interface its id names.
							HostContributionKind.ServiceContract => new XElement("Service",
								new XAttribute("id", contribution.Contract!.FullName!),
								new XAttribute("class", contribution.Type.FullName!)),
							_ => new XElement("Class",
								new XAttribute("id", id),
								new XAttribute("class", contribution.Type.FullName!)),
						};
						if (!string.IsNullOrEmpty(contribution.InsertBefore))
							item.Add(new XAttribute("insertbefore", contribution.InsertBefore));
						if (!string.IsNullOrEmpty(contribution.InsertAfter))
							item.Add(new XAttribute("insertafter", contribution.InsertAfter));
						if (contribution.OptionsGroup != null) {
							OptionsGroupNode(path, metadata?.Id ?? assemblyName, contribution.OptionsGroup).Add(Ordered(item, contribution.Order));
							continue;
						}
						path.Add(Ordered(Constrain(item, contribution.When, "Exclude"), contribution.Order));
					}
					if (opened)
						paths.Add((pathName, path));
				}
			}
			// [Contribution] static ProjectLanguage properties: a language's project binding and how the IDE presents its projects.
			Projects.ProjectLanguage[] languages = staticContributions
				.Where(p => p.PropertyType == typeof(Projects.ProjectLanguage))
				.Select(p => (Projects.ProjectLanguage?)p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			if (languages.Length > 0) {
				// A binding class or options panel runs in the IDE's process; a language without them (plain MSBuild projects) does not.
				var inProcessOnly = languages.Where(l => l.Binding != null || l.OptionsTabs.Count > 0).ToArray();
				if (metadata == null || (inProcessOnly.Length > 0 && !IsInProcess(extensions[0])))
					throw new InvalidOperationException($"{assemblyName} contributes project languages ({string.Join(", ", (metadata == null ? languages : inProcessOnly).Select(l => l.Id))}), which need an Extension with RequiresInProcessHosting.");
				var duplicate = languages.GroupBy(l => l.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
				if (duplicate != null)
					throw new InvalidOperationException($"Project language {duplicate.Key} is declared more than once.");
				XElement PathOf(string name)
				{
					XElement? existing = paths.FirstOrDefault(p => p.Path == name).Element;
					if (existing is null) {
						existing = new XElement("Path", new XAttribute("name", name));
						paths.Add((name, existing));
					}
					return existing;
				}
				var hostImports = new List<string>();
				foreach (Projects.ProjectLanguage language in languages) {
					if (language.Binding != null && language.Binding.Assembly != assembly)
						throw new InvalidOperationException($"Project binding {language.Binding.FullName} is not in {assemblyName}.");
					PathOf(ProjectBindingsPath).Add(new XElement("ProjectBinding",
						new XAttribute("id", language.Id),
						new XAttribute("guid", language.ProjectTypeGuid.ToString("B").ToUpperInvariant()),
						new XAttribute("supportedextensions", string.Join(";", language.SourceExtensions)),
						new XAttribute("projectfileextension", language.ProjectFileExtension),
						new XAttribute("class", language.Binding?.FullName ?? MSBuildProjectBindingClass),
						language.FolderProjectFile is { } folderProject
							? new object[] { new XAttribute("sdk", folderProject.Sdk), new XAttribute("sdkmarkers", string.Join(";", folderProject.Markers)) }
							: null));
					PathOf(ProjectFileFilterPath).Add(new XElement("FileFilter",
						new XAttribute("id", language.Id + ".Project"),
						new XAttribute("insertbefore", "AllFiles"),
						new XAttribute("name", $"{language.DisplayName} (*{language.ProjectFileExtension})"),
						new XAttribute("extensions", "*" + language.ProjectFileExtension)));
					if (language.ProjectIcon is { Name.Length: > 0 } projectIcon)
						PathOf(FileIconsPath).Add(new XElement("Icon",
							new XAttribute("id", language.Id + ".ProjectIcon"),
							new XAttribute("language", language.Id),
							new XAttribute("resource", projectIcon.Name)));
					foreach (string marker in language.FolderMarkers)
						PathOf(FolderMarkersPath).Add(new XElement("String", new XAttribute("id", language.Id + "." + marker), new XAttribute("text", marker)));
					foreach (string task in language.CompileTaskNames)
						PathOf(CompileTaskNamesPath).Add(new XElement("String", new XAttribute("id", task), new XAttribute("text", task)));
					if (!string.IsNullOrEmpty(language.TemplatesResourceNamespace))
						PathOf(BackendTemplatesPath).Add(new XElement("TemplateFile",
							new XAttribute("id", language.Id),
							new XAttribute("resourceNamespace", language.TemplatesResourceNamespace)));
					if (language.TemplateSubcategories.Count > 0)
						PathOf(BackendTemplatesPath).Add(new XElement("TemplateCategory",
							new XAttribute("id", language.Id),
							language.TemplateSubcategories.Select(c => new XElement("TemplateCategory",
								new XAttribute("id", c.Name),
								new XAttribute("sortOrder", c.SortOrder.ToString(System.Globalization.CultureInfo.InvariantCulture))))));
					var options = PathOf(ProjectOptionsRootPath + "/" + language.Id);
					foreach (Projects.ProjectOptionsTab tab in language.OptionsTabs) {
						options.Add(new XElement("OptionPanel",
							new XAttribute("id", tab.Panel.FullName!),
							new XAttribute("label", tab.DisplayName),
							new XAttribute("class", tab.Panel.FullName!)));
						// AddIn.FindType looks only in the add-in's own imports: an IDE panel needs its assembly imported.
						string panelAssembly = tab.Panel.Assembly.GetName().Name!;
						if (tab.Panel.Assembly != assembly && !hostImports.Contains(panelAssembly))
							hostImports.Add(panelAssembly);
					}
					// The managed pages (assembly name, output type, ...) describe compiled .NET projects, not plain MSBuild ones.
					if (language.Binding != null)
						options.Add(new XElement("Include", new XAttribute("id", "AllManaged"), new XAttribute("path", ProjectOptionsPath)));
				}
				XElement runtime = addIn.Element("Runtime")!;
				foreach (string host in hostImports) {
					if (!runtime.Elements("Import").Any(i => (string?)i.Attribute("assembly") == ":" + host))
						runtime.Add(new XElement("Import", new XAttribute("assembly", ":" + host)));
				}
			}
			// [Contribution] static FeatureFlag properties: the IDE's Preview Features options page lists them.
			Settings.FeatureFlag[] featureFlags = staticContributions
				.Where(p => p.PropertyType == typeof(Settings.FeatureFlag))
				.Select(p => (Settings.FeatureFlag?)p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			if (featureFlags.Length > 0) {
				var flags = new XElement("Path", new XAttribute("name", FeatureFlagsPath));
				foreach (Settings.FeatureFlag flag in featureFlags) {
					if (flags.Elements().Any(e => (string?)e.Attribute("id") == flag.Name))
						throw new InvalidOperationException($"Feature flag {flag.Name} is declared more than once.");
					flags.Add(new XElement("String",
						new XAttribute("id", flag.Name),
						new XAttribute("text", flag.DisplayName),
						string.IsNullOrEmpty(flag.Description) ? null : new XAttribute("description", flag.Description),
						flag.RequiresRestart ? new XAttribute("requiresRestart", "true") : null));
				}
				paths.Add((FeatureFlagsPath, flags));
			}
			// [Contribution] static Walkthrough properties: the IDE shows them without loading the extension.
			Shell.Walkthrough[] walkthroughs = staticContributions
				.Where(p => p.PropertyType == typeof(Shell.Walkthrough))
				.Select(p => (Shell.Walkthrough?)p.GetValue(null) ?? throw new InvalidOperationException($"{p.DeclaringType!.FullName}.{p.Name} returned null."))
				.ToArray();
			if (walkthroughs.Length > 0) {
				string? folder = string.IsNullOrEmpty(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location);
				var list = new XElement("Path", new XAttribute("name", WalkthroughsPath));
				foreach (Shell.Walkthrough walkthrough in walkthroughs) {
					if (walkthroughs.Count(w => w.Id == walkthrough.Id) > 1)
						throw new InvalidOperationException($"Walkthrough {walkthrough.Id} is declared more than once.");
					list.Add(WalkthroughItem(walkthrough, metadata?.Id ?? assemblyName,
						type => commands.Where(c => c.Type == type).Select(c => c.Configuration).FirstOrDefault(),
						picture => folder == null || File.Exists(Path.Combine(folder, picture))));
				}
				paths.Add((WalkthroughsPath, list));
			}
			// [Contribution] static Setting properties get one Tools > Options page, which the IDE renders itself.
			var orderedSettings = staticContributions
				.Where(p => p.PropertyType != typeof(Documents.FileType) && p.PropertyType != typeof(Documents.Templates) && p.PropertyType != typeof(Designers.Designer) && p.PropertyType != typeof(HostContribution) && p.PropertyType != typeof(BrokeredServiceConfiguration) && p.PropertyType != typeof(Projects.ProjectLanguage)
					&& p.PropertyType != typeof(Settings.FeatureFlag) && p.PropertyType != typeof(Shell.Walkthrough)
					&& p.PropertyType != typeof(MenuConfiguration) && p.PropertyType != typeof(ToolbarConfiguration)
					// Classification types and marker styles are read by the extension itself (ClassificationTypeConfiguration.RegisterContributions).
					&& p.PropertyType != typeof(Editor.ClassificationTypeConfiguration) && p.PropertyType != typeof(Editor.TextMarkerStyleConfiguration))
				.Select((property, index) => (Property: property, Index: index, Setting: property.GetValue(null) as Settings.Setting))
				// Grouped by category (each level in its Order, then first-seen order), then by the setting's Order.
				.OrderBy(s => CategoryOrderKey(s.Setting), StringComparer.Ordinal)
				.ThenBy(s => s.Setting?.Order ?? int.MaxValue)
				.ThenBy(s => s.Index)
				.ToList();
			// Placements name categories by full id; the page shows them by the categories' display-name paths.
			var categoryPaths = new Dictionary<string, string[]>(StringComparer.Ordinal);
			foreach (var s in orderedSettings.Where(s => s.Setting != null))
				foreach (Settings.SettingCategory category in Ancestors(s.Setting!))
					categoryPaths.TryAdd(category.FullId, PathOf(category));
			var settings = orderedSettings
				.Select(s => DescribeSetting(s.Property) is var description && s.Setting?.Placements is { Length: > 0 } placements
					&& placements.Where(p => p != null && categoryPaths.ContainsKey(p.Category)).OrderBy(p => p.Order ?? int.MaxValue)
						.Select(p => categoryPaths[p.Category]).ToArray() is { Length: > 0 } placed
					? description with { Placements = placed } : description)
				.ToArray();
			if (settings.Length > 0) {
				// A flag is stored as a setting of its name, so the two share one set of ids.
				var duplicate = settings.Select(s => s.Id).Concat(featureFlags.Select(f => f.Name)).GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
				if (duplicate != null)
					throw new InvalidOperationException($"Setting id {duplicate.Key} is declared more than once.");
				paths.Add(("/SharpDevelop/Dialogs/OptionsDialog", new XElement("Path", new XAttribute("name", "/SharpDevelop/Dialogs/OptionsDialog"),
					new XElement("OptionPanel",
						new XAttribute("id", (metadata?.Id ?? assemblyName) + ".Settings"),
						new XAttribute("label", metadata?.DisplayName ?? assemblyName),
						new XAttribute("extensionSettings", System.Text.Json.JsonSerializer.Serialize(settings))))));
			}
			// [Contribution] ExternalSettingsProvider classes: one Tools > Options page each, the IDE's settings page over the
			// values the provider keeps itself, under its category's display name.
			Type[] externalProviders = contributions.Where(t => typeof(Settings.ExternalSettingsProvider).IsAssignableFrom(t)).ToArray();
			if (externalProviders.Length > 0) {
				foreach (Type type in externalProviders) {
					var provider = (Settings.ExternalSettingsProvider)RuntimeHelpers.GetUninitializedObject(type);
					Settings.ExternalSettingsProviderConfiguration configuration = provider.ExternalSettingsProviderConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.ExternalSettingsProviderConfiguration returned null.");
					var panel = new XElement("OptionPanel",
						new XAttribute("id", type.FullName!),
						new XAttribute("label", Localized(configuration.DisplayName)),
						new XAttribute("externalSettingsProvider", type.FullName!),
						// The page's "Open" button, named after the store, when the provider can open it.
						Settings.ExternalSettingsProvider.CanOpenBackingStore(type)
							? new XAttribute("backingStore", Localized(configuration.BackingStoreDescription ?? configuration.DisplayName)) : null,
						new XAttribute("extensionSettings", System.Text.Json.JsonSerializer.Serialize(FlattenExternal(configuration.Settings, Array.Empty<Settings.ExternalSetting.Category>())
							.Select(s => WithProviderRules(InExternalCategories(DescribeExternalSetting(s.Setting), s.Path), configuration) with {
								CategoryTerms = Terms(s.Path.SelectMany(c => c.SearchKeywords.Concat(c.Tags.Select(t => (string)t)))
									.Concat(configuration.SearchKeywords).Concat(configuration.Tags.Select(t => (string)t))),
							}).ToArray())));
					OptionsNode(paths, metadata?.Id ?? assemblyName, configuration.ParentCategory, null).Add(Ordered(panel, configuration.Order));
				}
			}
			// [Contribution] OptionsPage classes: Tools > Options pages with the extension's own content, under their category.
			Type[] optionsPages = contributions.Where(t => typeof(Settings.OptionsPage).IsAssignableFrom(t)).ToArray();
			if (optionsPages.Length > 0) {
				foreach (Type type in optionsPages) {
					var page = (Settings.OptionsPage)RuntimeHelpers.GetUninitializedObject(type);
					Settings.OptionsPageConfiguration configuration = page.OptionsPageConfiguration
						?? throw new InvalidOperationException($"{type.FullName}.OptionsPageConfiguration returned null.");
					var panel = new XElement("OptionPanel",
						new XAttribute("id", type.FullName!),
						new XAttribute("label", configuration.Title),
						new XAttribute("class", type.FullName!),
						new XAttribute("extensionOptionsPage", "true"));
					OptionsNode(paths, metadata?.Id ?? assemblyName, configuration.ParentCategory, configuration.Category).Add(Ordered(panel, configuration.Order));
				}
			}
			foreach (var (_, element) in paths) {
				SortByOrder(element);
				addIn.Add(element);
			}
			XElement? lastImport = null;
			// A routed command's class, or an IDE service interface, in an assembly the IDE loads (such as
			// ICSharpCode.AvalonEdit or ICSharpCode.SharpDevelop) is found by name through an import of that assembly from
			// the IDE's folder.
			foreach (string hostAssembly in hostContributions
				.Select(h => h.Kind switch {
					HostContributionKind.RoutedCommand => h.Type.Assembly,
					HostContributionKind.ServiceContract => h.Contract!.Assembly,
					_ => null,
				})
				.Where(a => a != null && a != assembly)
				.Select(a => a!.GetName().Name!).Distinct(StringComparer.Ordinal))
				addIn.Element("Runtime")!.Add(new XElement("Import", new XAttribute("assembly", ":" + hostAssembly)));
			foreach (string import in addInImports ?? Array.Empty<string>()) {
				int slash = import.IndexOf('/');
				if (slash <= 0 || slash == import.Length - 1 || !import.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException($"An add-in import is AddInIdentity/Assembly.dll: {import}");
				string addInId = import.Substring(0, slash);
				var manifest = addIn.Element("Manifest")!;
				if (!manifest.Elements("Dependency").Any(d => (string?)d.Attribute("addin") == addInId))
					manifest.Add(new XElement("Dependency", new XAttribute("addin", addInId), new XAttribute("requirePreload", "true")));
				// Before the extension's own assembly, in the order given.
				var element = new XElement("Import", new XAttribute("assembly", "$" + import));
				if (lastImport == null)
					addIn.Element("Runtime")!.AddFirst(element);
				else
					lastImport.AddAfterSelf(element);
				lastImport = element;
			}
			foreach (var (name, value) in extraAttributes ?? Array.Empty<KeyValuePair<string, string>>())
				addIn.SetAttributeValue(name, value);
			// VS's localized strings: an extension's "%Key%" texts are string resources, which the IDE reads as ${res:Key}
			// from its .vsextension/string-resources.json (and the culture folders beside it).
			foreach (XAttribute attribute in addIn.Elements("Path").Descendants().Attributes())
				attribute.Value = Localized(attribute.Value);
			string location = assembly.Location;
			if (!string.IsNullOrEmpty(location) && File.Exists(Path.Combine(Path.GetDirectoryName(location)!, StringResourcesFile)))
				addIn.Element("Manifest")!.AddAfterSelf(new XElement("StringResources", new XAttribute("file", StringResourcesFile)));
			return new XDocument(addIn);
		}

		/// <summary>
		/// A TextEditorExtension codon for these extensions and document filters: the filters' extensions join the list, and
		/// their glob patterns become one regular expression over the full path.
		/// </summary>
		static XElement TextEditorExtension(Type type, IEnumerable<string> extensions, IReadOnlyList<Editor.DocumentFilter>? appliesTo)
		{
			var applies = appliesTo ?? Array.Empty<Editor.DocumentFilter>();
			string[] patterns = applies.Where(f => f.FileNamePattern != null).Select(f => f.FileNamePattern!).ToArray();
			return new XElement("TextEditorExtension",
				new XAttribute("id", type.FullName!),
				new XAttribute("class", type.FullName!),
				new XAttribute("extensions", string.Join(";", extensions.Concat(applies.SelectMany(f => f.Extensions))
					.Distinct(StringComparer.OrdinalIgnoreCase))),
				patterns.Length == 0 ? null : new XAttribute("fileNamePattern", string.Join("|", patterns.Select(p => "(" + p + ")"))));
		}

		/// <summary>Where an extension's string resources sit beside its assembly, as in VisualStudio.Extensibility.</summary>
		public const string StringResourcesFile = ".vsextension/string-resources.json";

		static readonly System.Text.RegularExpressions.Regex ResourceKey = new(@"^%([^%\s]+)%$");

		/// <summary>"%Key%" (the whole text) becomes "${res:Key}"; any other text is unchanged.</summary>
		public static string Localized(string text)
		{
			var match = ResourceKey.Match(text ?? string.Empty);
			return match.Success ? "${res:" + match.Groups[1].Value + "}" : text!;
		}

		/// <summary>A setting as the IDE's options page reads it from the manifest.</summary>
		public sealed record SettingDescription(string Id, string Kind, string DisplayName, string Default, int? Minimum = null, int? Maximum = null, SettingChoice[]? Choices = null)
		{
			/// <summary>The default an external setting declares, which "Reset to defaults" puts back; null for none.</summary>
			public string? DeclaredDefault { get; init; }

			/// <summary>The setting's description, shown under it; null for none.</summary>
			public string? Description { get; init; }

			/// <summary>True when a change takes effect only after a restart (VS's RequiresRestart); null otherwise.</summary>
			public bool? RequiresRestart { get; init; }

			/// <summary>The setting's help page (VS's HelpUri); null for none.</summary>
			public string? HelpUri { get; init; }

			/// <summary>The display names of its categories, outermost first; null when it has none.</summary>
			public string[]? Category { get; init; }

			/// <summary>Further words the page's filter finds the setting by (VS's SearchKeywords); null for none.</summary>
			public string[]? SearchKeywords { get; init; }

			/// <summary>The setting's tags (VS's Tags), which the page's filter also finds it by; null for none.</summary>
			public string[]? Tags { get; init; }

			/// <summary>An item property's environment variable whose valid value a new options-page row starts from; null for none.</summary>
			public string? EnvironmentVariableDefault { get; init; }

			/// <summary>The search keywords and tags of its categories and its external provider, which the filter also finds it by; null for none.</summary>
			public string[]? CategoryTerms { get; init; }

			/// <summary>A Decimal setting's range; null for none.</summary>
			public decimal? DecimalMinimum { get; init; }
			public decimal? DecimalMaximum { get; init; }

			/// <summary>A StringArray setting's item rules.</summary>
			public int? MinStringLength { get; init; }
			public int? MaxStringLength { get; init; }
			public bool? UniqueItems { get; init; }

			/// <summary>A formatted string (list) setting's SettingStringFormat name; null for other settings.</summary>
			public string? Format { get; init; }

			/// <summary>An ObjectArray setting's item properties, each described like a setting of its kind; null for other settings.</summary>
			public SettingDescription[]? ItemProperties { get; init; }

			/// <summary>The flag of the setting's SettingAlternateDefault, and that default as stored text; null for none.</summary>
			[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
			public string? AlternateDefaultFlag { get; init; }
			[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
			public string? AlternateDefault { get; init; }

			/// <summary>True for an item property the user cannot change; null otherwise.</summary>
			public bool? ReadOnly { get; init; }

			/// <summary>The setting's SettingRule JSON for when it is shown, and for when it can be changed; null for always.</summary>
			public string? VisibleWhen { get; init; }
			public string? EnabledWhen { get; init; }

			/// <summary>The setting's messages; null for none.</summary>
			public SettingMessageDescription[]? Messages { get; init; }

			/// <summary>An item property's SettingUniquenessConstraint name; null for none.</summary>
			public string? Uniqueness { get; init; }

			/// <summary>The item property an ObjectArray table focuses in a new row; null for the first.</summary>
			public string? InitialFocusProperty { get; init; }

			/// <summary>An enum item property that also takes values outside its choices; null for no.</summary>
			public bool? AllowsFreeformInput { get; init; }

			/// <summary>A sample value shown as a hint; null for none.</summary>
			public string? Example { get; init; }

			/// <summary>True when an EnumArray setting reads past stored ids that are no entry; null otherwise.</summary>
			public bool? ToleratesInvalidValues { get; init; }

			/// <summary>A list setting's item count limits; null for none.</summary>
			public int? MinArrayLength { get; init; }
			public int? MaxArrayLength { get; init; }

			/// <summary>False when the user cannot add, remove or change a list setting's items; null when they can.</summary>
			public bool? AllowAdditions { get; init; }
			public bool? AllowRemovals { get; init; }
			public bool? AllowItemEditing { get; init; }

			/// <summary>True when the options page lets the user pick one item of the list as its default; null otherwise.</summary>
			public bool? HasUserSelectableDefaultItem { get; init; }

			/// <summary>True when a list setting's item order matters; null otherwise.</summary>
			public bool? ItemsAreOrdered { get; init; }

			/// <summary>The setting's action buttons; null for none.</summary>
			public SettingActionDescription[]? Actions { get; init; }

			/// <summary>Where the IDE finds the actions: the declaring type's full name and the static property, joined by "|".</summary>
			public string? ActionSource { get; init; }

			/// <summary>The actions of the setting's innermost category, shown under its heading; null for none.</summary>
			public SettingActionDescription[]? CategoryActions { get; init; }

			/// <summary>The display-name paths of further categories that show a link to the setting (VS's Placements); null for none.</summary>
			public string[][]? Placements { get; init; }

			/// <summary>The actions of its outer categories, outermost first, each shown under that category's own heading; null for none.</summary>
			public OuterCategoryActions[]? OuterCategoryActions { get; init; }

			/// <summary>An external list's item actions, acting on the selected item; null for none.</summary>
			public SettingActionDescription[]? ItemActions { get; init; }

			/// <summary>Where the IDE finds them: as <see cref="ActionSource"/>, then "|" and the category's full id.</summary>
			public string? CategoryActionSource { get; init; }

			/// <summary>Where the IDE finds the preview of the setting's innermost category, in the same form; null for none.</summary>
			public string? CategoryPreviewSource { get; init; }
		}

		/// <summary>An outer category's actions: its path of display names, its actions and where the IDE finds them.</summary>
		public sealed record OuterCategoryActions(string[] Category, SettingActionDescription[] Actions, string Source);

		/// <summary>An action button: its (localized) title and SettingRule JSON for when it is enabled (null for always).</summary>
		public sealed record SettingActionDescription(string Title, string? EnabledWhen)
		{
			/// <summary>The button's tooltip; null for none.</summary>
			public string? Description { get; init; }

			/// <summary>An item action's DefaultActionPriority; null for 0 (left out of the manifest).</summary>
			public int? DefaultActionPriority { get; init; }
		}

		/// <summary>A note under a setting: its (localized) text, severity name and SettingRule JSON (null for always).</summary>
		public sealed record SettingMessageDescription(string Text, string Severity, string? VisibleWhen);

		static SettingDescription DescribeItemProperty(Settings.ArraySettingItemProperty property)
		{
			string Invariant(object value) => value switch {
				bool b => b ? "True" : "False",
				int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
				decimal d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
				_ => (string)value,
			};
			SettingDescription description = property switch {
				Settings.ArraySettingItemProperty.Boolean b => new SettingDescription(b.Id, "Boolean", Localized(b.DisplayName), Invariant(b.DefaultValue)),
				Settings.ArraySettingItemProperty.Integer i => new SettingDescription(i.Id, "Integer", Localized(i.DisplayName), Invariant(i.DefaultValue), i.Minimum, i.Maximum),
				Settings.ArraySettingItemProperty.Decimal d => new SettingDescription(d.Id, "Decimal", Localized(d.DisplayName), Invariant(d.DefaultValue)) {
					DecimalMinimum = d.Minimum, DecimalMaximum = d.Maximum,
				},
				Settings.ArraySettingItemProperty.Enum e => new SettingDescription(e.Id, "Enum", Localized(e.DisplayName), e.DefaultValue,
					Choices: e.Values.Select(c => new SettingChoice(c.Id, Localized(c.DisplayName))).ToArray()) {
					AllowsFreeformInput = e.AllowsFreeformInput ? true : null,
				},
				Settings.ArraySettingItemProperty.FormattedString f => new SettingDescription(f.Id, "String", Localized(f.DisplayName), f.DefaultValue) {
					Format = f.Format.Name, Example = f.Example,
				},
				Settings.ArraySettingItemProperty.String s => new SettingDescription(s.Id, "String", Localized(s.DisplayName), s.DefaultValue) {
					MinStringLength = s.MinStringLength == 0 ? null : s.MinStringLength, MaxStringLength = s.MaxStringLength, Example = s.Example,
				},
				_ => throw new NotSupportedException("Unsupported item property type " + property.GetType()),
			};
			return description with {
				Description = property.Description is { Length: > 0 } text ? Localized(text) : null,
				ReadOnly = property.IsEditable ? null : true,
				Tags = property.Tags is { Length: > 0 } tags ? tags.Select(t => (string)t).Where(t => t.Length > 0).ToArray() : null,
				EnvironmentVariableDefault = string.IsNullOrEmpty(property.EnvironmentVariableDefault) ? null : property.EnvironmentVariableDefault,
				Uniqueness = property.Uniqueness?.Name,
				EnabledWhen = property.EnabledWhen?.ToJson(),
				Messages = property.Messages is { Length: > 0 } messages
					? messages.Where(m => m != null).Select(m => new SettingMessageDescription(Localized(m.Text), m.Severity, m.VisibleWhen?.ToJson())).ToArray()
					: null,
			};
		}

		// A sortable key of a setting's category path: each level's Order (none last), then its full id.
		static string CategoryOrderKey(Settings.Setting? setting)
		{
			var levels = new List<Settings.SettingCategory>();
			for (Settings.SettingCategory? category = setting?.ParentCategory; category != null; category = category.ParentCategory)
				levels.Insert(0, category);
			return string.Join("/", levels.Select(c => ((long)(c.Order ?? int.MaxValue) - int.MinValue).ToString("D10", System.Globalization.CultureInfo.InvariantCulture) + ":" + c.FullId));
		}

		static string[]? CategoryNames(Settings.Setting setting)
		{
			var names = new List<string>();
			for (Settings.SettingCategory? category = setting.ParentCategory; category != null; category = category.ParentCategory)
				names.Insert(0, Localized(category.DisplayName));
			return names.Count == 0 ? null : names.ToArray();
		}

		// A category's display names, outermost first, as CategoryNames gives them for its own settings.
		static string[] PathOf(Settings.SettingCategory category)
		{
			var names = new List<string>();
			for (Settings.SettingCategory? c = category; c != null; c = c.ParentCategory)
				names.Insert(0, Localized(c.DisplayName));
			return names.ToArray();
		}

		static IEnumerable<Settings.SettingCategory> Ancestors(Settings.Setting setting)
		{
			for (Settings.SettingCategory? category = setting.ParentCategory; category != null; category = category.ParentCategory)
				yield return category;
		}

		// Search terms for the page's filter: localized, without blanks or repeats; null for none.
		static string[]? Terms(IEnumerable<string?> terms)
		{
			string[] list = terms.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Localized(t!)).Distinct(StringComparer.Ordinal).ToArray();
			return list.Length == 0 ? null : list;
		}

		/// <summary>One entry of an enum setting: the stored id and the shown name.</summary>
		public sealed record SettingChoice(string Id, string DisplayName);

		static SettingDescription DescribeSetting(PropertyInfo property)
		{
			if (!typeof(Settings.Setting).IsAssignableFrom(property.PropertyType) || property.GetIndexParameters().Length != 0)
				throw new InvalidOperationException($"[Contribution] property {property.DeclaringType!.FullName}.{property.Name} must be a static Setting.");
			object? value = property.GetValue(null);
			SettingDescription description = value switch {
				Settings.Setting<bool> b => new SettingDescription(b.Id, "Boolean", Localized(b.DisplayName), b.DefaultValue ? "True" : "False"),
				Settings.Setting<int> i => new SettingDescription(i.Id, "Integer", Localized(i.DisplayName), i.DefaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture), i.Minimum, i.Maximum),
				Settings.Setting<decimal> d => new SettingDescription(d.Id, "Decimal", Localized(d.DisplayName), d.DefaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture)) {
					DecimalMinimum = d.DecimalMinimum, DecimalMaximum = d.DecimalMaximum,
				},
				Settings.Setting<Settings.ArraySettingItem[]> { ItemProperties: { } itemProperties } o => new SettingDescription(o.Id, "ObjectArray", Localized(o.DisplayName),
					// The same JSON the setting stores: one object per item, its members in the declared property order.
					System.Text.Json.JsonSerializer.Serialize(o.DefaultValue.Select(item => itemProperties.ToDictionary(p => p.Id, p => item[p.Id])))) {
					ItemProperties = itemProperties.Select(DescribeItemProperty).ToArray(), UniqueItems = o.UniqueItems ? true : null,
				},
				Settings.Setting<string[]> { StringFormat: { } listFormat } fl => new SettingDescription(fl.Id, "StringArray", Localized(fl.DisplayName), System.Text.Json.JsonSerializer.Serialize(fl.DefaultValue)) {
					Format = listFormat.Name, UniqueItems = fl.UniqueItems ? true : null,
				},
				Settings.Setting<string> { StringFormat: { } format } f => new SettingDescription(f.Id, "String", Localized(f.DisplayName), f.DefaultValue) {
					Format = format.Name,
				},
				Settings.Setting<string[]> { EnumEntries: { } selectable } m => new SettingDescription(m.Id, "EnumArray", Localized(m.DisplayName), System.Text.Json.JsonSerializer.Serialize(m.DefaultValue),
					Choices: selectable.Select(c => new SettingChoice(c.Id, Localized(c.DisplayName))).ToArray()) {
					ToleratesInvalidValues = m.ToleratesInvalidValues ? true : null,
				},
				Settings.Setting<string[]> a => new SettingDescription(a.Id, "StringArray", Localized(a.DisplayName), System.Text.Json.JsonSerializer.Serialize(a.DefaultValue)) {
					MinStringLength = a.MinStringLength == 0 ? null : a.MinStringLength, MaxStringLength = a.MaxStringLength, UniqueItems = a.UniqueItems ? true : null,
				},
				Settings.Setting<string> { EnumEntries: { } entries } e => new SettingDescription(e.Id, "Enum", Localized(e.DisplayName), e.DefaultValue,
					Choices: entries.Select(c => new SettingChoice(c.Id, Localized(c.DisplayName))).ToArray()),
				Settings.Setting<string> s => new SettingDescription(s.Id, "String", Localized(s.DisplayName), s.DefaultValue),
				null => throw new InvalidOperationException($"{property.DeclaringType!.FullName}.{property.Name} returned null."),
				_ => throw new NotSupportedException($"{property.DeclaringType!.FullName}.{property.Name}: unsupported setting type {value.GetType()}."),
			};
			var setting = (Settings.Setting)value;
			if (setting.InitialFocusProperty != null && description.Kind == "ObjectArray") {
				if (!description.ItemProperties!.Any(p => p.Id == setting.InitialFocusProperty))
					throw new InvalidOperationException($"{property.DeclaringType!.FullName}.{property.Name}: InitialFocusProperty {setting.InitialFocusProperty} is no item property.");
				description = description with { InitialFocusProperty = setting.InitialFocusProperty };
			}
			if (setting.Example != null && description.Kind is "String" or "StringArray")
				description = description with { Example = setting.Example };
			if (description.Kind is "StringArray" or "EnumArray" or "ObjectArray") {
				if (setting.MinArrayLength < 0 || setting.MaxArrayLength < setting.MinArrayLength)
					throw new InvalidOperationException($"{property.DeclaringType!.FullName}.{property.Name}: MinArrayLength {setting.MinArrayLength} and MaxArrayLength {setting.MaxArrayLength} are not a range.");
				description = description with {
					MinArrayLength = setting.MinArrayLength == 0 ? null : setting.MinArrayLength,
					MaxArrayLength = setting.MaxArrayLength,
					AllowAdditions = setting.AllowAdditions ?? setting.AllowAdditionsAndRemovals ? null : false,
					AllowRemovals = setting.AllowRemovals ?? setting.AllowAdditionsAndRemovals ? null : false,
					AllowItemEditing = setting.AllowItemEditing ? null : false,
					ItemsAreOrdered = setting.ItemsAreOrdered ? true : null,
					HasUserSelectableDefaultItem = setting.HasUserSelectableDefaultItem ? true : null,
				};
			}
			return description with {
				AlternateDefaultFlag = Hosting.ExtensibilityHosting.AlternateDefaultOf(setting).FlagName,
				AlternateDefault = Hosting.ExtensibilityHosting.AlternateDefaultOf(setting).Default,
				Description = setting.Description is { Length: > 0 } text ? Localized(text) : null,
				RequiresRestart = setting.RequiresRestart == true ? true : null,
				HelpUri = setting.HelpUri?.ToString(),
				Category = CategoryNames(setting),
				CategoryTerms = Terms(Ancestors(setting).SelectMany(c => c.SearchKeywords.Concat(c.Tags.Select(t => (string)t)))),
				SearchKeywords = setting.SearchKeywords is { Length: > 0 } keywords ? keywords.Where(k => !string.IsNullOrWhiteSpace(k)).Select(Localized).ToArray() : null,
				Tags = setting.Tags is { Length: > 0 } tags ? tags.Select(t => (string)t).Where(t => t.Length > 0).ToArray() : null,
				VisibleWhen = setting.VisibleWhen?.ToJson(),
				EnabledWhen = setting.EnabledWhen?.ToJson(),
				Messages = setting.Messages is { Length: > 0 } messages
					? messages.Where(m => m != null).Select(m => new SettingMessageDescription(Localized(m.Text), m.Severity, m.VisibleWhen?.ToJson())).ToArray()
					: null,
				// Indexes must match setting.Actions at run time, so a null entry is an error rather than skipped.
				Actions = setting.Actions is { Length: > 0 } actions
					? actions.Select(a => a == null
						? throw new InvalidOperationException($"{property.DeclaringType!.FullName}.{property.Name}: Actions holds null.")
						: new SettingActionDescription(Localized(a.Title), a.EnabledWhen?.ToJson())).ToArray()
					: null,
				ActionSource = setting.Actions is { Length: > 0 } ? property.DeclaringType!.FullName + "|" + property.Name : null,
				CategoryActions = setting.ParentCategory?.Actions is { Length: > 0 } categoryActions
					? categoryActions.Select(a => a == null
						? throw new InvalidOperationException($"Category {setting.ParentCategory.FullId}: Actions holds null.")
						: new SettingActionDescription(Localized(a.Title), a.EnabledWhen?.ToJson())).ToArray()
					: null,
				CategoryActionSource = setting.ParentCategory?.Actions is { Length: > 0 }
					? property.DeclaringType!.FullName + "|" + property.Name + "|" + setting.ParentCategory.FullId : null,
				CategoryPreviewSource = setting.ParentCategory?.Preview?.Factory != null
					? property.DeclaringType!.FullName + "|" + property.Name + "|" + setting.ParentCategory.FullId : null,
				OuterCategoryActions = Ancestors(setting).Skip(1).Reverse().Where(c => c.Actions is { Length: > 0 })
					.Select(c => new OuterCategoryActions(
						PathOf(c),
						c.Actions.Select(a => a == null
							? throw new InvalidOperationException($"Category {c.FullId}: Actions holds null.")
							: new SettingActionDescription(Localized(a.Title), a.EnabledWhen?.ToJson())).ToArray(),
						property.DeclaringType!.FullName + "|" + property.Name + "|" + c.FullId)).ToArray() is { Length: > 0 } outer ? outer : null,
			};
		}

		static SettingDescription WithListOptions<T>(SettingDescription description, Settings.ExternalArraySetting<T> list)
		{
			if (list.MinArrayLength < 0 || list.MaxArrayLength < list.MinArrayLength)
				throw new InvalidOperationException($"{list.Id}: MinArrayLength {list.MinArrayLength} and MaxArrayLength {list.MaxArrayLength} are not a range.");
			if (list.ItemActions?.Any(a => a == null) == true)
				throw new InvalidOperationException($"{list.Id}: ItemActions holds null.");
			if (list.ItemActions is { Length: > 0 } itemActions)
				description = description with { ItemActions = itemActions.Select(a => new SettingActionDescription(Localized(a.Title), null) {
					Description = a.Description is { } d ? Localized(d) : null,
					DefaultActionPriority = a.DefaultActionPriority == 0 ? null : a.DefaultActionPriority,
				}).ToArray() };
			return description with {
				MinArrayLength = list.MinArrayLength == 0 ? null : list.MinArrayLength, MaxArrayLength = list.MaxArrayLength,
				AllowAdditions = list.AllowAdditions ?? list.AllowAdditionsAndRemovals ? null : false,
				AllowRemovals = list.AllowRemovals ?? list.AllowAdditionsAndRemovals ? null : false,
				AllowItemEditing = list.AllowItemEditing ? null : false, ItemsAreOrdered = list.ItemsAreOrdered ? true : null,
			};
		}

		// The settings that hold values with their categories (outermost first), in page order: each level by Order,
		// then as declared.
		static IEnumerable<(Settings.ExternalSetting Setting, Settings.ExternalSetting.Category[] Path)> FlattenExternal(IEnumerable<Settings.ExternalSetting> settings, Settings.ExternalSetting.Category[] path)
			=> settings.Select((s, i) => (Setting: s, Index: i)).OrderBy(s => s.Setting.Order ?? int.MaxValue).ThenBy(s => s.Index)
				.SelectMany(s => s.Setting is Settings.ExternalSetting.Category category
					? FlattenExternal(category.Settings, path.Append(category).ToArray())
					: new[] { (s.Setting, path) });

		// The provider's own VisibleWhen and EnabledWhen apply to each of its settings, with the setting's own rules.
		static SettingDescription WithProviderRules(SettingDescription description, Settings.ExternalSettingsProviderConfiguration configuration)
		{
			static string? Both(Settings.SettingRule? outer, string? inner)
				=> outer == null ? inner : inner == null ? outer.ToJson() : Settings.SettingRule.And(outer, Settings.SettingRule.FromJson(inner)).ToJson();
			return description with {
				VisibleWhen = Both(configuration.VisibleWhen, description.VisibleWhen),
				EnabledWhen = Both(configuration.EnabledWhen, description.EnabledWhen),
			};
		}

		// A setting inside categories: headed by their names, and shown only while their VisibleWhen rules hold as well.
		static SettingDescription InExternalCategories(SettingDescription description, Settings.ExternalSetting.Category[] path)
		{
			if (path.Length == 0)
				return description;
			var rules = path.Where(c => c.VisibleWhen != null).Select(c => c.VisibleWhen!).ToList();
			if (description.VisibleWhen != null)
				rules.Add(Settings.SettingRule.FromJson(description.VisibleWhen));
			return description with {
				Category = path.Select(c => Localized(c.DisplayName)).ToArray(),
				VisibleWhen = rules.Count == 0 ? null : rules.Count == 1 ? rules[0].ToJson() : Settings.SettingRule.And(rules.ToArray()).ToJson(),
			};
		}

		// The declared default in the form the provider reports values in; null for none. Each setting class formats its own
		// values, in a member that only it and the extensibility assembly see.
		static string? DeclaredDefaultText(Settings.ExternalSetting setting)
		{
			Type type = setting.GetType();
			if (type.GetProperty("HasDefaultValue")?.GetValue(setting) is not true)
				return null;
			MethodInfo format = type.GetMethod("FormatValue", BindingFlags.Instance | BindingFlags.NonPublic)
				?? throw new InvalidOperationException(type.FullName + " formats no values.");
			return (string?)format.Invoke(setting, new[] { type.GetProperty("DefaultValue")!.GetValue(setting) });
		}

		// An external setting as the settings page describes a setting of its kind; the value comes from the provider, so the
		// default only fills a value the provider could not give.
		static SettingDescription DescribeExternalSetting(Settings.ExternalSetting setting)
		{
			SettingDescription description = setting switch {
				Settings.ExternalSetting.Boolean b => new SettingDescription(b.Id, "Boolean", Localized(b.DisplayName), "False"),
				Settings.ExternalSetting.Integer i => new SettingDescription(i.Id, "Integer", Localized(i.DisplayName), (i.Minimum ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture), i.Minimum, i.Maximum),
				Settings.ExternalSetting.Decimal d => new SettingDescription(d.Id, "Decimal", Localized(d.DisplayName), (d.Minimum ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture)) {
					DecimalMinimum = d.Minimum, DecimalMaximum = d.Maximum,
				},
				Settings.ExternalSetting.Enum e => new SettingDescription(e.Id, "Enum", Localized(e.DisplayName), e.Entries.Count > 0 ? e.Entries[0].Id : string.Empty,
					Choices: e.Entries.Select(c => new SettingChoice(c.Id, Localized(c.DisplayName))).ToArray()),
				Settings.ExternalSetting.FormattedString f => new SettingDescription(f.Id, "String", Localized(f.DisplayName), string.Empty) {
					Format = f.Format.Name, Example = f.Example,
				},
				Settings.ExternalSetting.StringArray sa => new SettingDescription(sa.Id, "StringArray", Localized(sa.DisplayName), "[]") {
					MinStringLength = sa.MinStringLength is null or 0 ? null : sa.MinStringLength, MaxStringLength = sa.MaxStringLength,
					UniqueItems = sa.ItemsAreUnique ? true : null, Example = sa.Example,
				},
				Settings.ExternalSetting.FormattedStringArray fa => new SettingDescription(fa.Id, "StringArray", Localized(fa.DisplayName), "[]") {
					Format = fa.Format.Name, UniqueItems = fa.ItemsAreUnique ? true : null, Example = fa.Example,
				},
				Settings.ExternalSetting.EnumArray ea => new SettingDescription(ea.Id, "EnumArray", Localized(ea.DisplayName), "[]",
					Choices: ea.Entries.Select(c => new SettingChoice(c.Id, Localized(c.DisplayName))).ToArray()) {
					ToleratesInvalidValues = ea.ToleratesInvalidValues ? true : null,
				},
				Settings.ExternalSetting.ObjectArray oa => new SettingDescription(oa.Id, "ObjectArray", Localized(oa.DisplayName), "[]") {
					ItemProperties = oa.ItemProperties.Select(DescribeItemProperty).ToArray(),
					InitialFocusProperty = oa.InitialFocusProperty != null && oa.ItemProperties.Any(p => p.Id == oa.InitialFocusProperty) ? oa.InitialFocusProperty
						: oa.InitialFocusProperty == null ? null : throw new InvalidOperationException($"{oa.Id}: InitialFocusProperty {oa.InitialFocusProperty} is no item property."),
				},
				Settings.ExternalSetting.String t => new SettingDescription(t.Id, "String", Localized(t.DisplayName), string.Empty) {
					MinStringLength = t.MinStringLength is null or 0 ? null : t.MinStringLength, MaxStringLength = t.MaxStringLength, Example = t.Example,
				},
				null => throw new InvalidOperationException("An external setting is null."),
				_ => throw new NotSupportedException("Unsupported external setting type " + setting.GetType()),
			};
			description = setting switch {
				Settings.ExternalArraySetting<string> strings => WithListOptions(description, strings),
				Settings.ExternalArraySetting<Settings.ArraySettingItem> objects => WithListOptions(description, objects),
				_ => description,
			};
			return description with {
				DeclaredDefault = DeclaredDefaultText(setting),
				Description = setting.Description is { Length: > 0 } text ? Localized(text) : null,
				SearchKeywords = setting.SearchKeywords is { Length: > 0 } keywords ? keywords.Where(k => !string.IsNullOrWhiteSpace(k)).Select(Localized).ToArray() : null,
				Tags = setting.Tags is { Length: > 0 } tags ? tags.Select(t => (string)t).Where(t => t.Length > 0).ToArray() : null,
				VisibleWhen = setting.VisibleWhen?.ToJson(),
				EnabledWhen = setting.EnabledWhen?.ToJson(),
				Messages = setting.Messages is { Length: > 0 } messages
					? messages.Where(m => m != null).Select(m => new SettingMessageDescription(Localized(m.Text), m.Severity, m.VisibleWhen?.ToJson())).ToArray()
					: null,
			};
		}

		static bool IsInProcess(Type extensionType)
			=> ((Extension)RuntimeHelpers.GetUninitializedObject(extensionType)).ExtensionConfiguration?.RequiresInProcessHosting == true;

		/// <summary>
		/// The element an options page is declared in: the path of one of the IDE's own nodes (<see cref="Settings.KnownSettingCategories"/>),
		/// the node of one of the extension's groups, or the dialog's path itself. A path already opened is joined.
		/// </summary>
		static XElement OptionsNode(List<(string Path, XElement Element)> paths, string extensionId, Settings.SettingCategory? category, string? group)
		{
			OptionsCategory? known = category == null ? null
				: category == Settings.KnownSettingCategories.General ? OptionsCategory.General
				: category == Settings.KnownSettingCategories.Coding ? OptionsCategory.Coding
				: category == Settings.KnownSettingCategories.TextEditor ? OptionsCategory.TextEditor
				: category == Settings.KnownSettingCategories.Tools ? OptionsCategory.Tools
				: null;
			string pathName = known is { } node ? OptionsPath(node) : OptionsDialogPath;
			XElement? path = paths.FirstOrDefault(p => p.Path == pathName).Element;
			if (path == null) {
				path = new XElement("Path", new XAttribute("name", pathName));
				paths.Add((pathName, path));
			}
			if (known == null && category != null)
				group = Localized(category.DisplayName);
			return known != null || group == null ? path : OptionsGroupNode(path, extensionId, group);
		}

		/// <summary>The top-level Tools &gt; Options node of one of the extension's groups, added to the dialog's path when absent.</summary>
		static XElement OptionsGroupNode(XElement dialog, string extensionId, string group)
		{
			// The group may be a ${res:...} label: its id keeps only letters, digits and dots.
			string id = extensionId + ".Options." + new string(group.Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_').ToArray()).Trim('_');
			XElement? node = dialog.Elements("OptionPanel").FirstOrDefault(e => (string?)e.Attribute("id") == id);
			if (node == null) {
				node = new XElement("OptionPanel", new XAttribute("id", id), new XAttribute("label", group));
				dialog.Add(node);
			}
			return node;
		}

		// The IDE keeps a path's items in manifest order (each follows the one before it), so a menu or toolbar lists the
		// extension's items by their Order; a separator stays just before its item. Submenus are sorted the same way.
		static void SortByOrder(XElement element)
		{
			if (element.Elements().Any(e => e.Annotation<ToolBarOrder>() != null)) {
				var items = element.Elements().ToList();
				element.RemoveNodes();
				element.Add(items.OrderBy(e => e.Annotation<ToolBarOrder>()?.Value ?? 0));
			}
			foreach (XElement menu in element.Elements().SelectMany(e => e.Name == "ComplexCondition" ? e.Elements("MenuItem") : new[] { e })
				.Where(e => (e.Name == "MenuItem" && (string?)e.Attribute("type") == "Menu") || (e.Name == "ToolbarItem" && (string?)e.Attribute("type") == "DropDownButton")
					|| (e.Name == "OptionPanel" && e.HasElements)))
				SortByOrder(menu);
		}

		// The IDE's own Edit commands, as its Edit menu shows them (ICSharpCode.SharpDevelop.addin).
		static XElement HostCommandItem(string id, HostCommand command)
		{
			// The Debug menu's item, with its label, icon, shortcut and condition.
			if (command == HostCommand.ToggleBreakpoint)
				return new XElement("Include", new XAttribute("id", id), new XAttribute("item", "/SharpDevelop/Workbench/MainMenu/Debug/Toggle Breakpoint"));
			(string label, string icon) = command switch {
				HostCommand.Cut => ("${res:XML.MainMenu.EditMenu.Cut}", "Icons.16x16.CutIcon"),
				HostCommand.Copy => ("${res:XML.MainMenu.EditMenu.Copy}", "Icons.16x16.CopyIcon"),
				HostCommand.Paste => ("${res:XML.MainMenu.EditMenu.Paste}", "Icons.16x16.PasteIcon"),
				HostCommand.Delete => ("${res:XML.MainMenu.EditMenu.Delete}", "Icons.16x16.DeleteIcon"),
				_ => throw new NotSupportedException("Unknown host command " + command),
			};
			return new XElement("MenuItem", new XAttribute("id", id), new XAttribute("label", label), new XAttribute("icon", icon),
				new XAttribute("command", command.ToString()));
		}

		sealed record ToolBarOrder(int Value);

		/// <summary>
		/// Where a command's item goes in <paramref name="placement"/>: the placement's own position
		/// (<see cref="CommandPlacement.WithInsertPosition"/>) when it has one, else the command's InsertBefore/InsertAfter in a
		/// menu; a toolbar has none of the command's, whose anchors name menu items.
		/// </summary>
		static (string? InsertBefore, string? InsertAfter) InsertPosition(CommandConfiguration configuration, CommandPlacement placement) =>
			placement.HasInsertPosition ? (placement.InsertBefore, placement.InsertAfter)
			: placement.IsToolBar ? (null, null)
			: !string.IsNullOrEmpty(configuration.InsertBefore) || !string.IsNullOrEmpty(configuration.InsertAfter) ? (configuration.InsertBefore, configuration.InsertAfter)
			: DefaultInsertPosition(placement.AddInTreePath);

		/// <summary>
		/// Where an item goes in an IDE menu when neither its placement nor its command says. The Tools menu ends with
		/// Options after its LastSeparator, so an item without a position, which would otherwise be appended after Options,
		/// goes into the group above it (between Separator2 and LastSeparator), as Visual Studio keeps Options last.
		/// </summary>
		static (string? InsertBefore, string? InsertAfter) DefaultInsertPosition(string path) =>
			path == CommandPlacement.KnownPlacements.ToolsMenu.AddInTreePath ? ("LastSeparator", "Separator2") : (null, null);

		static string ItemId(Type type, CommandConfiguration configuration) => string.IsNullOrEmpty(configuration.ItemId) ? type.FullName! : configuration.ItemId;

		/// <summary>Marks a toolbar item with its order; menu items keep the order they were added in.</summary>
		static XElement Ordered(XElement item, int order)
		{
			item.AddAnnotation(new ToolBarOrder(order));
			return item;
		}

		/// <summary>
		/// The MenuItem or ToolbarItem of a command, with the codon properties the IDE's menu and keyboard services read as
		/// they do for built-in commands, wrapped in its EnabledWhen/VisibleWhen conditions (native AddInTree conditions,
		/// evaluated by the IDE without loading the extension).
		/// </summary>
		/// <param name="withShortcuts">Whether this item carries the command's shortcuts (the first item of the command only).
		/// Several are separated by ';', which the IDE's key binding service reads as one command's list.</param>
		/// <param name="insertBefore">The id of the item it comes before, from <see cref="InsertPosition"/>; null for a child of
		/// the extension's own menu or toolbar, whose children keep their declared order.</param>
		/// <param name="insertAfter">The id of the item it comes after, likewise.</param>
		static XElement CommandItem(Type type, CommandConfiguration configuration, bool isToolBar, string where, bool withShortcuts, string? insertBefore, string? insertAfter)
		{
			XElement item;
			string? tooltip = !string.IsNullOrEmpty(configuration.TooltipText) ? configuration.TooltipText
				: !string.IsNullOrEmpty(configuration.Description) ? configuration.Description : null;
			string? icon = configuration.Icon is { Name.Length: > 0 } moniker ? moniker.Name : null;
			bool showsIcon = configuration.IconSettings != IconSettings.None && icon != null;
			if (isToolBar) {
				if (icon == null && configuration.IconSettings != IconSettings.None)
					throw new InvalidOperationException($"{type.FullName} is placed on a toolbar ({where}) and needs an Icon (or IconSettings.None).");
				item = new XElement("ToolbarItem",
					new XAttribute("id", ItemId(type, configuration)),
					new XAttribute("tooltip", tooltip ?? configuration.DisplayName),
					new XAttribute("class", type.FullName!));
				if (configuration.IconSettings != IconSettings.IconOnly)
					item.Add(new XAttribute("label", configuration.DisplayName));
			} else {
				item = new XElement("MenuItem",
					new XAttribute("id", ItemId(type, configuration)),
					new XAttribute("label", configuration.DisplayName),
					new XAttribute("class", type.FullName!));
				if (tooltip != null)
					item.Add(new XAttribute("tooltip", tooltip));
			}
			var shortcuts = configuration.EffectiveShortcuts;
			if (withShortcuts && shortcuts.Count > 0) {
				item.Add(new XAttribute("shortcut", string.Join("; ", shortcuts.Select(s => s.ToString()))));
				// The conditions of single shortcuts, as XML text: a codon has no elements of its own besides its sub-items.
				if (shortcuts.Any(s => s.ActivationConstraint is not null))
					item.Add(new XAttribute("shortcutwhen", string.Concat(shortcuts.Where(s => s.ActivationConstraint is not null)
						.Select(s => new XElement("When", new XAttribute("shortcut", s.ToString()), ToCondition(s.ActivationConstraint!)).ToString(SaveOptions.DisableFormatting)))));
			}
			if (showsIcon)
				item.Add(new XAttribute("icon", icon));
			if (!string.IsNullOrEmpty(insertBefore))
				item.Add(new XAttribute("insertbefore", insertBefore));
			if (!string.IsNullOrEmpty(insertAfter))
				item.Add(new XAttribute("insertafter", insertAfter));
			if (typeof(ToggleCommand).IsAssignableFrom(type) || configuration.Flags.HasFlag(CommandFlags.CanToggle))
				item.Add(new XAttribute("type", "CheckBox"));
			item = ConstrainCommand(item, type, CommandState.Enabled, configuration.EnabledWhen, "Disable");
			return ConstrainCommand(item, type, CommandState.Visible, configuration.VisibleWhen, "Exclude");
		}

		/// <summary>
		/// Wraps a command's item in its EnabledWhen or VisibleWhen constraint, overridable at run time by the state the command
		/// sets (<c>SetEnabledState</c>, <c>SetVisibilityState</c>): the item is enabled (visible) when that state is true, or
		/// when none is set and the constraint holds (always, without a constraint).
		/// </summary>
		static XElement ConstrainCommand(XElement item, Type type, CommandState state, ActivationConstraint? constraint, string action)
			=> new XElement("ComplexCondition", new XAttribute("action", action), new XElement("And", CommandCondition(type, state, constraint)), item);

		static XElement CommandCondition(Type type, CommandState state, ActivationConstraint? constraint)
		{
			XElement StateIs(string value) => new XElement("Condition",
				new XAttribute("name", "ExtensionCommandState"),
				new XAttribute("command", type.FullName!),
				new XAttribute("state", state.ToString()),
				new XAttribute("value", value));
			return constraint is null
				? new XElement("Not", StateIs("False"))
				: new XElement("Or", StateIs("True"), new XElement("And", new XElement("Not", StateIs("Set")), ToCondition(constraint)));
		}

		/// <summary>
		/// A walkthrough's codon with a Step for each step. Conditions that do not decide whether the item exists (a step is
		/// done, its button is enabled) are XML text in an attribute, as a shortcut's are.
		/// </summary>
		/// <param name="walkthrough">The walkthrough.</param>
		/// <param name="ownerId">The extension's id, which makes the walkthrough's id unique among all extensions.</param>
		/// <param name="configurationOf">The configuration of a [Contribution] command of the extension; null for another type.</param>
		/// <param name="pictureExists">Whether a picture's relative path names a file beside the assembly.</param>
		public static XElement WalkthroughItem(Shell.Walkthrough walkthrough, string ownerId, Func<Type, CommandConfiguration?> configurationOf, Func<string, bool> pictureExists)
		{
			static string Text(XElement condition) => condition.ToString(SaveOptions.DisableFormatting);
			string id = ownerId + "." + walkthrough.Id;
			var item = new XElement("Walkthrough",
				new XAttribute("id", id),
				new XAttribute("title", walkthrough.Title),
				new XAttribute("description", walkthrough.Description),
				new XAttribute("order", walkthrough.Order));
			if (walkthrough.Group is { } group)
				item.Add(new XAttribute("group", group.Title));
			foreach (Shell.WalkthroughStep step in walkthrough.Steps) {
				var element = new XElement("Step",
					new XAttribute("id", step.Id),
					new XAttribute("title", step.Title),
					new XAttribute("text", step.Text));
				if (step.Action is { } action) {
					element.Add(new XAttribute("label", action.DisplayName));
					if (action.CommandType is { } type) {
						CommandConfiguration configuration = configurationOf(type)
							?? throw new InvalidOperationException($"Step {step.Id} of the walkthrough {id} runs {type.FullName}, which is not a [Contribution] command of this extension.");
						element.Add(new XAttribute("class", type.FullName!),
							new XAttribute("actionwhen", Text(CommandCondition(type, CommandState.Enabled, configuration.EnabledWhen))
								+ Text(CommandCondition(type, CommandState.Visible, configuration.VisibleWhen))));
					} else {
						element.Add(new XAttribute("link", action.Address!));
					}
				}
				if (step.CompletedWhen is not null)
					element.Add(new XAttribute("donewhen", Text(ToCondition(step.CompletedWhen))));
				if (!string.IsNullOrEmpty(step.Picture)) {
					if (Path.IsPathRooted(step.Picture) || step.Picture.Contains('\\') || step.Picture.Split('/').Contains(".."))
						throw new InvalidOperationException($"The picture {step.Picture} of step {step.Id} of the walkthrough {id} must be a relative path with '/' inside the extension's folder.");
					if (!pictureExists(step.Picture))
						throw new InvalidOperationException($"The picture {step.Picture} of step {step.Id} of the walkthrough {id} is not beside the assembly; is it copied to the output?");
					element.Add(new XAttribute("picture", step.Picture));
				}
				if (!string.IsNullOrEmpty(step.PictureDescription))
					element.Add(new XAttribute("picturedescription", step.PictureDescription));
				item.Add(element);
			}
			return Constrain(item, walkthrough.VisibleWhen, "Exclude");
		}

		/// <summary>The id of a [Contribution] menu or toolbar property: its declaring type and name, '+' of a nested type as '.'.</summary>
		static string ContributionId(PropertyInfo property) => (property.DeclaringType!.FullName + "." + property.Name).Replace('+', '.');

		static void AddMenusAndToolbars(Assembly assembly, (Type Type, CommandConfiguration Configuration)[] commands,
			List<(string Path, XElement Element)> paths, HashSet<Type> shortcutsWritten)
		{
			PropertyInfo[] properties = GetLoadableTypes(assembly)
				.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
				.Where(p => p.IsDefined(typeof(ContributionAttribute), inherit: false)
					&& (p.PropertyType == typeof(MenuConfiguration) || p.PropertyType == typeof(ToolbarConfiguration)))
				.OrderBy(p => p.DeclaringType!.FullName, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal)
				.ToArray();
			CommandConfiguration ConfigurationOf(Type commandType, string owner)
			{
				foreach (var c in commands)
					if (c.Type == commandType)
						return c.Configuration;
				throw new InvalidOperationException($"{owner} lists {commandType.FullName}, which is not a [Contribution] command of {assembly.GetName().Name}.");
			}
			void AddChildren(XElement container, IReadOnlyList<MenuChild> children, string id, bool isToolBar)
			{
				int index = 0;
				XElement Separator() => new XElement(isToolBar ? "ToolbarItem" : "MenuItem", new XAttribute("type", "Separator"),
					new XAttribute("id", id + ".Separator" + index++));
				bool previous = false; // whether an item came before (a group then starts with a separator)
				for (int i = 0; i < children.Count; i++) {
					MenuChild child = children[i];
					switch (child.Kind) {
						case MenuChildKind.Separator:
							container.Add(Separator());
							previous = false;
							break;
						case MenuChildKind.Command:
							container.Add(CommandItem(child.CommandType!, ConfigurationOf(child.CommandType!, id), isToolBar, id,
								withShortcuts: shortcutsWritten.Add(child.CommandType!), insertBefore: null, insertAfter: null));
							previous = true;
							break;
						case MenuChildKind.Menu:
							if (isToolBar)
								throw new InvalidOperationException($"The toolbar {id} cannot hold a submenu.");
							MenuConfiguration submenu = child.Submenu!;
							string submenuId = id + "." + index++;
							var element = new XElement("MenuItem",
								new XAttribute("id", submenuId),
								new XAttribute("label", submenu.DisplayName),
								new XAttribute("type", "Menu"));
							AddChildren(element, submenu.Children, submenuId, false);
							container.Add(Constrain(element, submenu.VisibleWhen, "Exclude"));
							previous = true;
							break;
						case MenuChildKind.Group:
							if (previous)
								container.Add(Separator());
							AddChildren(container, child.Children, id + ".Group" + index++, isToolBar);
							previous = true;
							// what follows a group is set apart from it
							if (i + 1 < children.Count && children[i + 1].Kind is not (MenuChildKind.Separator or MenuChildKind.Group)) {
								container.Add(Separator());
								previous = false;
							}
							break;
					}
				}
			}
			// Tool window toolbars: each under its pad's toolbar path, which the IDE's tool window renderer builds above
			// the content. A [Contribution] toolbar listing the same items is that toolbar, not also a main-window one.
			var toolWindowToolbars = new HashSet<string>(StringComparer.Ordinal);
			foreach (Type type in GetLoadableTypes(assembly)
				.Where(t => t.IsClass && !t.IsAbstract && t.IsDefined(typeof(ContributionAttribute), inherit: false)
					&& typeof(ToolWindows.ToolWindow).IsAssignableFrom(t)
					&& !typeof(Documents.DocumentEditor).IsAssignableFrom(t) && !typeof(Settings.OptionsPage).IsAssignableFrom(t))
				.OrderBy(t => t.FullName, StringComparer.Ordinal)) {
				var window = (ToolWindows.ToolWindow)RuntimeHelpers.GetUninitializedObject(type);
				ToolWindows.ToolWindowToolbar? windowToolbar = window.ToolWindowConfiguration?.Toolbar;
				ToolbarConfiguration? toolbar = windowToolbar?.Toolbar;
				if (toolbar is null)
					continue;
				if (toolbar.Children.Count == 0)
					throw new InvalidOperationException($"The toolbar of {type.FullName} lists no items.");
				string toolbarId = type.FullName!.Replace('+', '.');
				AddChildren(Container(paths, CommandPlacement.PadToolBar(toolbarId, windowToolbar!.Placement)), toolbar.Children, toolbarId + ".ToolBar", true);
				toolWindowToolbars.Add(Signature(toolbar));
			}
			foreach (PropertyInfo property in properties) {
				string id = ContributionId(property);
				object? value = property.GetValue(null) ?? throw new InvalidOperationException($"{property.DeclaringType!.FullName}.{property.Name} returned null.");
				if (value is ToolbarConfiguration shown && toolWindowToolbars.Contains(Signature(shown)))
					continue;
				if (value is MenuConfiguration menu) {
					if (menu.Placements.Count == 0)
						throw new InvalidOperationException($"The menu {id} has no Placements.");
					foreach (CommandPlacement placement in menu.Placements) {
						if (placement.IsToolBar)
							throw new InvalidOperationException($"The menu {id} is placed on a toolbar ({placement.AddInTreePath}); use a ToolbarConfiguration.");
						XElement container = Container(paths, placement);
						var (insertBefore, insertAfter) = placement.HasInsertPosition ? (placement.InsertBefore, placement.InsertAfter)
							: !string.IsNullOrEmpty(menu.InsertBefore) || !string.IsNullOrEmpty(menu.InsertAfter) ? (menu.InsertBefore, menu.InsertAfter)
							: DefaultInsertPosition(placement.AddInTreePath);
						var element = new XElement("MenuItem",
							new XAttribute("id", id),
							new XAttribute("label", menu.DisplayName),
							new XAttribute("type", "Menu"),
							string.IsNullOrEmpty(insertBefore) ? null : new XAttribute("insertbefore", insertBefore),
							string.IsNullOrEmpty(insertAfter) ? null : new XAttribute("insertafter", insertAfter));
						AddChildren(element, menu.Children, id, false);
						container.Add(Ordered(Constrain(element, menu.VisibleWhen, "Exclude"), menu.Order));
					}
				} else {
					var toolbar = (ToolbarConfiguration)value;
					XElement container = Container(paths, CommandPlacement.ToolBar(id));
					AddChildren(container, toolbar.Children, id, true);
				}
			}
		}

		// What a toolbar holds, to recognise the [Contribution] property a tool window's toolbar was read from.
		static string Signature(ToolbarConfiguration toolbar) => toolbar.DisplayName + "|" + Signature(toolbar.Children);

		static string Signature(IReadOnlyList<MenuChild> children) => string.Join(",", children.Select(c => c.Kind switch {
			MenuChildKind.Command => c.CommandType!.FullName,
			MenuChildKind.Group => "(" + Signature(c.Children) + ")",
			MenuChildKind.Menu => "menu:" + c.Submenu!.DisplayName,
			_ => "-",
		}));

		static XElement Constrain(XElement item, ActivationConstraint? constraint, string action)
		{
			if (constraint is null)
				return item;
			// A ComplexCondition must start with <And>, <Or> or <Not>.
			return new XElement("ComplexCondition", new XAttribute("action", action),
				new XElement("And", ToCondition(constraint)),
				item);
		}

		static XElement ToCondition(ActivationConstraint constraint) => constraint.Kind switch {
			ActivationConstraintKind.ClientContext => new XElement("Condition",
				new XAttribute("name", "ExtensionClientContext"),
				new XAttribute("key", constraint.Key!),
				new XAttribute("pattern", constraint.Pattern!)),
			ActivationConstraintKind.SolutionExists => new XElement("Condition", new XAttribute("name", "SolutionOpen")),
			ActivationConstraintKind.And => new XElement("And", constraint.Operands.Select(ToCondition)),
			ActivationConstraintKind.Or => new XElement("Or", constraint.Operands.Select(ToCondition)),
			ActivationConstraintKind.Not => new XElement("Not", ToCondition(constraint.Operands[0])),
			_ => throw new NotSupportedException("Unknown activation constraint " + constraint.Kind),
		};

		static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
		{
			try {
				return assembly.GetTypes();
			} catch (ReflectionTypeLoadException ex) {
				throw new InvalidOperationException($"Cannot load the types of {assembly.GetName().Name}: " + string.Join("; ", ex.LoaderExceptions.Select(e => e?.Message).Distinct()), ex);
			}
		}
	}
}
