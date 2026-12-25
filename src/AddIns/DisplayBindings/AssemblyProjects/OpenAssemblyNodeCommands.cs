#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.Decompiler;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The menu of an open assembly in the Projects pad.</summary>
	static class OpenAssemblyNode
	{
		internal static readonly CommandPlacement Menu = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlyProjectNode");

		internal static async Task<OpenAssemblies.Entry?> GetSelectedAsync(IClientContext context, CancellationToken cancellationToken)
			=> await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false) is { } folder
				? OpenAssemblies.Items.FirstOrDefault(entry => FileUtility.IsEqualFileName(entry.Assembly.Folder, folder)) : null;

		/// <summary>The menu of several open assemblies.</summary>
		internal static readonly CommandPlacement MenuOfSeveral = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlyProjectNodes");

		/// <summary>The folders of the assemblies <see cref="MenuOfSeveral"/> is shown for; empty for any other menu.</summary>
		internal static IReadOnlyList<string> GetSelectedFolders(IClientContext context)
			=> (SDExtensibilityHost.CallerOf(context) as ISelectedPathsSource)?.SelectedPaths ?? [];
	}

	[Contribution]
	public sealed class SaveProjectCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.SaveProject}") {
			Placements = [OpenAssemblyNode.Menu],
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await OpenAssemblyNode.GetSelectedAsync(context, cancellationToken) is not { Assembly: var assembly }
				|| await Extensibility.Shell().ShowOpenFolderDialogAsync(new FolderDialogOptions(), cancellationToken) is not { } folder)
				return;
			string message;
			var icon = PromptOptions.OK;
			try {
				using var reporter = await Extensibility.Shell().StartProgressReportingAsync(assembly.Name, new ProgressReporterOptions(isWorkCancellable: true), cancellationToken);
				using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, reporter.CancellationToken);
				var result = await ProjectExport.SaveAsync(assembly.AssemblyFile, folder, assembly.Settings.Clone(), assembly.Header, new Progress(reporter), linked.Token, OpenAssemblies.SelectedPdb(assembly.AssemblyFile));
				message = StringParser.Parse("${res:AssemblyProjects.SavedProject}", new StringTagPair("Path", result.ProjectFile));
				if (result.Errors.Count > 0) {
					message += Environment.NewLine + StringParser.Parse("${res:AssemblyProjects.SavedProjectErrors}", new StringTagPair("Count", result.Errors.Count.ToString()));
					foreach (string error in result.Errors)
						LoggingService.Warn($"Saving {assembly.AssemblyFile} as a project: {error}");
				}
			} catch (OperationCanceledException) {
				return;
			} catch (FolderNotEmptyException ex) {
				message = StringParser.Parse("${res:AssemblyProjects.FolderNotEmpty}", new StringTagPair("Path", ex.Folder));
				icon = PromptOptions.ErrorConfirm;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				message = ex.Message;
				icon = PromptOptions.ErrorConfirm;
			}
			await Extensibility.Shell().ShowPromptAsync(message, icon, cancellationToken);
		}

		sealed class Progress(ProgressReporter reporter) : IProgress<DecompilationProgress>
		{
			int percent = -1;

			public void Report(DecompilationProgress value)
			{
				int now = (int)(100L * value.UnitsCompleted / Math.Max(1, value.TotalUnits));
				if (Interlocked.Exchange(ref percent, now) != now)
					reporter.Report(new ProgressStatus(now, $"{value.UnitsCompleted} / {value.TotalUnits}"));
			}
		}
	}

	[Contribution]
	public sealed class CloseAssemblyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Global.Close}") {
			Placements = [
				OpenAssemblyNode.Menu.WithInsertPosition(insertAfter: "OpenDevelop.AssemblyProjects.SaveProjectCommand"),
				OpenAssemblyNode.MenuOfSeveral.WithInsertPosition(insertAfter: "OpenDevelop.AssemblyProjects.CompareSelectedAssembliesCommand"),
			],
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var folders = OpenAssemblyNode.GetSelectedFolders(context);
			if (folders.Count == 0 && await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false) is { } selected)
				folders = [selected];
			foreach (string folder in folders)
				if (ReadOnlyProjects.Items.FirstOrDefault(project => FileUtility.IsEqualFileName(project.Folder, folder)) is { } project)
					await OpenAssemblies.CloseAsync(project).ConfigureAwait(false);
		}
	}
}
