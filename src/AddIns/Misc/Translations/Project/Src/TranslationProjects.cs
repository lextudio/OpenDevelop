using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Exceptions;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Projects;

namespace ICSharpCode.Translations;

/// <summary>
/// Translation projects (<c>.transproj</c>): MSBuild projects, which may use the translation SDK. Their items name the neutral
/// files, by patterns, so that a new add-in's texts are in the project as soon as they exist.
/// </summary>
public static class TranslationProjects
{
	[Contribution]
	public static ProjectLanguage Language { get; } = new("Translation", "Translation project files", new Guid("5C0B7E0E-52B4-4C0E-9A53-6B6E7C1F2D84"),
		TranslationWorkspace.ProjectExtension, Termbase.FileExtension) {
		ProjectIcon = "Icons.16x16.Localize",
	};

	/// <summary>New Project's "Translation Project" (Templates/TranslationProject).</summary>
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.Templates Templates { get; } = new("ICSharpCode.Translations.Templates", "Templates");

	static IDisposable? fileListRegistration, openedRegistration;

	/// <summary>Shows the neutral files in the Projects pad; called once at startup.</summary>
	internal static void RegisterFileList() => fileListRegistration ??= ProjectFileNestingProviderRegistry.Register(new SourceFileList());

	/// <summary>Shows a translation project that was opened on its own, and the language that was open last; called once at startup.</summary>
	internal static void ShowWhenOpened()
	{
		if (openedRegistration != null) return;
		openedRegistration = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe((_, e) => Queue(e.Solution));
		if (SD.ProjectService.CurrentSolution is { } open) Queue(open);

		static void Queue(ISolution solution) => SD.MainThread.InvokeAsyncAndForget(() => { if (SD.ProjectService.CurrentSolution == solution) ShowOnlyProject(solution); });
	}

	// A solution that has other projects too is opened for them.
	static void ShowOnlyProject(ISolution solution)
	{
		if (!WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild) || solution.Projects.Count() != 1 || solution.Projects.First() is not MSBuildBasedProject project || !IsTranslationProject(project.FileName)) return;
		var workspace = WorkspaceOf(project);
		if (workspace.Sources.Count == 0) return;
		ShowOverview(project);
		if (LastPlace.LanguageOf(project.Preferences) is { Length: > 0 } language && workspace.Languages.Contains(language, StringComparer.OrdinalIgnoreCase)) ShowLanguage(workspace, language);
	}

	sealed class SourceFileList : IProjectFileNestingProvider
	{
		public bool AppliesToProject(string projectFilePath) => IsTranslationProject(projectFilePath);
		public bool IsSupportedProjectItem(string projectFilePath, string physicalPath) => true;
		public bool IsSupportedProjectItemType(string projectFilePath, string itemType) => itemType == TranslationWorkspace.SourceItem;
		public string? GetParentDisplayPath(string projectFilePath, string displayPath, IReadOnlySet<string> projectDisplayPaths) => null;
	}

	static bool IsTranslationProject(string path) => string.Equals(Path.GetExtension(path), TranslationWorkspace.ProjectExtension, StringComparison.OrdinalIgnoreCase);

	/// <summary>The open translation project with this file; for an empty path the first one.</summary>
	internal static MSBuildBasedProject? Find(string projectFile = "")
		=> SD.ProjectService.CurrentSolution?.Projects.OfType<MSBuildBasedProject>()
			.FirstOrDefault(p => IsTranslationProject(p.FileName) && (projectFile.Length == 0 || FileUtility.IsEqualFileName(p.FileName, projectFile)));

	/// <summary>What MSBuild makes of the project.</summary>
	internal static TranslationWorkspace WorkspaceOf(MSBuildBasedProject project) => new(project.FileName,
		project.GetItemsOfType(new ItemType(TranslationWorkspace.SourceItem)).Select(item => item.FileName?.ToString()).OfType<string>(),
		project.GetEvaluatedProperty(TranslationWorkspace.LanguagesProperty), project.GetEvaluatedProperty(TranslationWorkspace.TermbaseProperty),
		project.GetEvaluatedProperty(TranslationWorkspace.SourceLanguageProperty), project.GetEvaluatedProperty(TranslationWorkspace.XliffFolderProperty), ReferencesOf(project)) {
		BuildsCultureFiles = string.Equals(project.GetEvaluatedProperty(TranslationWorkspace.SdkProperty), "true", StringComparison.OrdinalIgnoreCase),
	};

	/// <summary>The projects and packages whose terms the project uses, in the order in which the build of the SDK reads them.</summary>
	static IReadOnlyList<TranslationReference> ReferencesOf(MSBuildBasedProject project)
	{
		var references = new List<TranslationReference>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(project.FileName) };
		using var collection = new ProjectCollection();
		foreach (var item in project.GetItemsOfType(ItemType.ProjectReference)) AddProject(item.FileName);
		foreach (var item in project.GetItemsOfType(new ItemType(TranslationWorkspace.ReferenceItem)))
			references.Add(new(Path.GetFullPath(item.FileName), item.GetEvaluatedMetadata(TranslationWorkspace.LanguagesProperty) ?? ""));
		return references;

		void AddProject(string path)
		{
			path = Path.GetFullPath(path);
			if (!IsTranslationProject(path) || !seen.Add(path)) return;
			var folder = Path.GetDirectoryName(path)!;
			Project referenced;
			try {
				referenced = collection.LoadProject(path);
			} catch (Exception ex) when (ex is InvalidProjectFileException or IOException or UnauthorizedAccessException) {
				LoggingService.Warn("Translation project " + path + ": " + ex.Message);
				// Its terms have the project's name unless it says otherwise. A missing file is reported where the terms are read.
				references.Add(new(Path.ChangeExtension(path, Termbase.FileExtension)));
				return;
			}
			var workspace = new TranslationWorkspace(path, [], null, referenced.GetPropertyValue(TranslationWorkspace.TermbaseProperty));
			if (File.Exists(workspace.TermbasePath)) references.Add(new(workspace.TermbasePath, referenced.GetPropertyValue(TranslationWorkspace.LanguagesProperty)));
			foreach (var item in referenced.GetItems("ProjectReference").ToList()) AddProject(Path.Combine(folder, item.EvaluatedInclude.Replace('\\', Path.DirectorySeparatorChar)));
			foreach (var item in referenced.GetItems(TranslationWorkspace.ReferenceItem))
				references.Add(new(Path.GetFullPath(Path.Combine(folder, item.EvaluatedInclude)), item.GetMetadataValue(TranslationWorkspace.LanguagesProperty)));
		}
	}

	/// <summary>Shows the project's languages and files, in the tab that has them already if there is one.</summary>
	internal static TranslationOverviewView? ShowOverview(MSBuildBasedProject project)
	{
		var workspace = WorkspaceOf(project);
		if (workspace.Sources.Count == 0) {
			SD.MessageService.ShowMessage(StringParser.Format("${res:Translator.Project.NoSources}", Path.GetFileName(project.FileName), Path.GetDirectoryName(project.FileName)));
			return null;
		}
		if (SD.Workbench.ViewContentCollection.OfType<TranslationOverviewView>().FirstOrDefault(v => FileUtility.IsEqualFileName(v.Model.Workspace.ProjectFile, workspace.ProjectFile)) is { } open) {
			open.Model.Show(workspace); // the project may have been changed
			open.WorkbenchWindow.SelectWindow();
			return open;
		}
		var view = new TranslationOverviewView(workspace);
		SD.Workbench.ShowView(view);
		return view;
	}

	/// <summary>
	/// Brings the XLIFF files of all languages and the files the program reads together (<see cref="TranslationWorkspace.Synchronize"/>),
	/// after saving what is open of the project, and says what was different.
	/// </summary>
	internal static async Task<(XliffChanges Changes, int Written, string Message)> SynchronizeAsync(MSBuildBasedProject project, bool writesProgramFiles, TranslationOrigin? origin = null)
	{
		var workspace = WorkspaceOf(project);
		if (workspace.BuildsCultureFiles) writesProgramFiles = false; // the build does it
		foreach (var view in SD.Workbench.ViewContentCollection.OfType<TranslationProjectView>().Where(v => FileUtility.IsEqualFileName(v.Workspace.ProjectFile, workspace.ProjectFile)))
			foreach (var file in ((IViewContent)view).Files.Where(f => f.IsDirty).ToList()) file.SaveToDisk();
		var results = await Task.Run(() => {
			Termbase? termbase = null;
			var errors = new List<TranslationWorkspace.ReadError>();
			try { termbase = workspace.OpenTermbase(); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { errors.Add(new(Path.GetFileName(workspace.TermbasePath), ex.Message)); }
			var all = workspace.Languages.AsParallel().AsOrdered().Select(language => {
				var own = new List<TranslationWorkspace.ReadError>();
				try {
					var (changes, written) = workspace.Synchronize(language, termbase, writesProgramFiles, own, origin);
					return (Changes: changes, Written: written.Count, Errors: own);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
					own.Add(new(language + XliffFile.FileExtension, ex.Message));
					return (Changes: new XliffChanges(), Written: 0, Errors: own);
				}
			}).ToList();
			return (All: all, Errors: errors.Concat(all.SelectMany(r => r.Errors)).ToList());
		});
		var total = new XliffChanges();
		foreach (var result in results.All) total.Add(result.Changes);
		var count = results.All.Sum(r => r.Written);
		var message = writesProgramFiles ? StringParser.Format("${res:Translator.Xliff.Written}", count, total.Taken)
			: StringParser.Format("${res:Translator.Xliff.Updated}", total.Added, total.Changed, total.Removed, total.ToCheck);
		foreach (var error in results.Errors.Distinct()) message += "\n" + StringParser.Format("${res:Translator.Project.FileNotRead}", error.Name, error.Message);
		return (total, count, message);
	}

	/// <summary>Shows all entries of a language.</summary>
	internal static TranslationProjectView ShowLanguage(TranslationWorkspace workspace, string language)
	{
		if (SD.Workbench.ViewContentCollection.OfType<TranslationProjectView>().FirstOrDefault(v => FileUtility.IsEqualFileName(v.Workspace.ProjectFile, workspace.ProjectFile)
			&& string.Equals(v.Language, language, StringComparison.OrdinalIgnoreCase)) is { } open) {
			open.WorkbenchWindow.SelectWindow();
			return open;
		}
		var view = new TranslationProjectView(workspace, language);
		SD.Workbench.ShowView(view);
		return view;
	}
}

/// <summary>The menu of a translation project: Translate.</summary>
[Contribution]
public sealed class OpenTranslationsCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:Translator.Project.Open}") {
		Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
		VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Project.Language, "^Translation$"),
		Icon = "Icons.16x16.Localize",
		InsertBefore = "CombineBuildGroupSeparator",
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var active = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
		await SD.MainThread.InvokeAsync(() => {
			if (active != null && TranslationProjects.Find(active.Path) is { } project) TranslationProjects.ShowOverview(project);
		});
	}
}

/// <summary>The menu of a translation project: Update Translation Files, which brings the XLIFF files up to date with the program's.</summary>
[Contribution]
public sealed class UpdateXliffCommand : XliffCommand
{
	public override CommandConfiguration CommandConfiguration => Configuration("${res:Translator.Xliff.Update}", "Icons.16x16.Refresh");
	private protected override bool WritesProgramFiles => false;
}

/// <summary>The menu of a translation project: Write Program Files, which writes what was translated in the XLIFF files, with another tool for example.</summary>
[Contribution]
public sealed class WriteProgramFilesCommand : XliffCommand
{
	public override CommandConfiguration CommandConfiguration => Configuration("${res:Translator.Xliff.Write}", "Icons.16x16.SaveAll");
	private protected override bool WritesProgramFiles => true;
}

public abstract class XliffCommand : Command
{
	private protected static CommandConfiguration Configuration(string name, string icon) => new(name) {
		Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
		VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Project.Language, "^Translation$"),
		Icon = icon,
		InsertBefore = "CombineBuildGroupSeparator",
	};

	private protected abstract bool WritesProgramFiles { get; }

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var active = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
		if (active == null) return;
		await await SD.MainThread.InvokeAsync(async () => {
			if (TranslationProjects.Find(active.Path) is not { } project) return;
			if (TranslationProjects.WorkspaceOf(project).XliffFolder == null) {
				SD.MessageService.ShowMessage(StringParser.Format("${res:Translator.Xliff.None}", Path.GetFileName(project.FileName), TranslationWorkspace.XliffFolderProperty));
				return;
			}
			var (_, _, message) = await TranslationProjects.SynchronizeAsync(project, WritesProgramFiles);
			SD.MessageService.ShowMessage(message);
		});
	}
}
