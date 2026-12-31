using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Reloads the projects that import a changed file, as <see cref="ProjectChangeWatcher"/> does for a changed project file.
	/// Looks when the main window becomes active and when an editor saves such a file; the files themselves are not watched.
	/// </summary>
	sealed class ImportedFilesRefresh
	{
		readonly ImportedFileChanges changes = new();
		bool checking, checkAgain;

		public ImportedFilesRefresh()
		{
			MessageBus<SolutionOpenedMessageEventArgs>.Subscribe((_, _) => Check());
			MessageBus<ProjectReloadedMessageEventArgs>.Subscribe((_, e) => {
				if (e.Project is MSBuildBasedProject project)
					changes.Reloaded(project);
			});
			FileUtility.FileSaved += (_, e) => {
				if (changes.Has(e.FileName))
					SD.MainThread.InvokeAsyncAndForget(Check, DispatcherPriority.Background);
			};
		}

		public void OnWindowActivated(object sender, EventArgs e)
		{
			if (FileChangeWatcher.DetectExternalChangesOption && !FileChangeWatcher.AllChangeWatchersDisabled)
				Check();
		}

		void Check() => CheckAsync().FireAndForget();

		async Task CheckAsync()
		{
			checkAgain = true;
			if (checking)
				return;
			checking = true;
			try {
				while (checkAgain && SD.ProjectService.CurrentSolution is { } solution) {
					checkAgain = false;
					var projects = solution.Projects.OfType<MSBuildBasedProject>().ToArray();
					foreach (var project in await Task.Run(() => changes.Take(projects))) {
						// One at a time, below the priority of input: evaluating a large one takes seconds.
						bool reloaded = await SD.MainThread.InvokeAsync(() => SD.ProjectService.CurrentSolution != solution
							|| !solution.Projects.Contains(project) || SD.ProjectService.ReloadProject(project), DispatcherPriority.Background);
						if (!reloaded) {
							LoggingService.Info("Reloading solution after a file that " + project.Name + " imports changed.");
							await SD.ProjectService.OpenSolutionOrProjectAsync(solution.FileName);
							break;
						}
					}
				}
			} finally {
				checking = false;
			}
		}
	}
}
