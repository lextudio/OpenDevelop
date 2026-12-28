using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Projects;

namespace ICSharpCode.Translations;

/// <summary>
/// Translation projects (<c>.transproj</c>): MSBuild projects that need no SDK and build nothing. Their items name the neutral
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

	static IDisposable? fileListRegistration;

	/// <summary>Shows the neutral files in the Projects pad; called once at startup.</summary>
	internal static void RegisterFileList() => fileListRegistration ??= ProjectFileNestingProviderRegistry.Register(new SourceFileList());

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
		project.GetEvaluatedProperty(TranslationWorkspace.SourceLanguageProperty));

	/// <summary>Shows the project's languages and files, in the tab that has them already if there is one.</summary>
	internal static TranslationOverviewView? ShowOverview(MSBuildBasedProject project)
	{
		var workspace = WorkspaceOf(project);
		if (workspace.Sources.Count == 0) {
			SD.MessageService.ShowMessage(StringParser.Format("${res:Translator.Project.NoSources}", Path.GetFileName(project.FileName), TranslationWorkspace.SourceItem));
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
