using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Keeps the projects of the open solution in step with files other programs create, delete or rename: their wildcards
	/// (an SDK project's default items) are read again, and <see cref="ProjectFilesChangedMessageEventArgs"/> tells the
	/// Projects pad and the language service. An open folder (<see cref="FolderWorkspace"/>) is watched the same way, so
	/// the Folder View shows such files too; its message names no project.
	/// </summary>
	public sealed class ProjectFilesMonitor : IDisposable
	{
		static readonly TimeSpan delay = TimeSpan.FromMilliseconds(500);

		readonly IDisposable opened, closed;
		readonly SemaphoreSlim oneAtATime = new SemaphoreSlim(1);
		readonly HashSet<FileName> missing = new HashSet<FileName>();
		ISolution solution;
		ProjectDirectoryWatcher watcher;
		bool disposed;

		/// <summary>Main thread.</summary>
		public ProjectFilesMonitor()
		{
			opened = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe((_, e) => Watch(e.Solution));
			closed = MessageBus<SolutionClosedMessageEventArgs>.Subscribe((_, _) => Watch(null));
			FolderWorkspace.Changed += FolderChanged;
			Watch(SD.ProjectService.CurrentSolution);
		}

		public void Dispose()
		{
			disposed = true;
			opened.Dispose();
			closed.Dispose();
			FolderWorkspace.Changed -= FolderChanged;
			Watch(null);
		}

		void FolderChanged(object sender, EventArgs e)
		{
			if (solution == null)
				StartWatcher();
		}

		void Watch(ISolution newSolution)
		{
			if (solution != null)
				solution.Projects.CollectionChanged -= ProjectsChanged;
			solution = newSolution;
			if (solution != null)
				solution.Projects.CollectionChanged += ProjectsChanged;
			StartWatcher();
		}

		void ProjectsChanged(IReadOnlyCollection<IProject> removedItems, IReadOnlyCollection<IProject> addedItems)
		{
			// Reloading a project replaces it by one in the same directory.
			if (!removedItems.Select(p => p.Directory).ToHashSet().SetEquals(addedItems.Select(p => p.Directory)))
				StartWatcher();
		}

		void StartWatcher()
		{
			watcher?.Dispose();
			watcher = null;
			if (disposed)
				return;
			if (solution is { } watched) {
				watcher = new ProjectDirectoryWatcher(watched.Projects.Select(p => p.Directory.ToString()).ToArray(),
					paths => OnChangedAsync(watched, paths).FireAndForget(), delay,
					sourcesWritten: files => OnSourcesWritten(watched, files));
			} else if (FolderWorkspace.Current is { } openFolder) {
				// A folder and a solution are never open together (FolderWorkspace.Open closes the solution). The Folder View
				// shows build output and hidden folders too, so only what it leaves out goes unwatched.
				watcher = new ProjectDirectoryWatcher([openFolder.Root], _ => OnFolderChangedAsync(openFolder).FireAndForget(), delay,
					IsLeftOutOfFolderView);
			}
		}

		void OnSourcesWritten(ISolution watched, IReadOnlyCollection<string> files)
		{
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (!disposed && watched == SD.ProjectService.CurrentSolution)
					MessageBus.Send(this, new SourceFilesChangedMessageEventArgs(files));
			});
		}

		static bool IsLeftOutOfFolderView(string root, string path)
			=> Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
				.Any(FolderWorkspace.IsLeftOutOfFolderView);

		async Task OnFolderChangedAsync(FolderWorkspace.Session watched)
		{
			await SD.MainThread.InvokeAsync(() => {
				if (!disposed && watched == FolderWorkspace.Current && SD.ProjectService.CurrentSolution == null)
					MessageBus.Send(this, new ProjectFilesChangedMessageEventArgs(Array.Empty<IProject>()));
			});
		}

		/// <summary>Whether a file the project names went or came back. Many programs save by replacing the file: that is neither.</summary>
		bool IsMissingOrBack(IProject project, string path)
		{
			var fileName = FileName.Create(path);
			return project.IsFileInProject(fileName) && (File.Exists(path) ? missing.Remove(fileName) : missing.Add(fileName));
		}

		async Task OnChangedAsync(ISolution watched, IReadOnlyCollection<string> paths)
		{
			await oneAtATime.WaitAsync();
			try {
				var changed = new List<IProject>();
				foreach (var project in watched.Projects.CreateSnapshot()) {
					var directory = project.Directory.ToString();
					if (!paths.Any(path => FileUtility.IsBaseDirectory(directory, path) || FileUtility.IsBaseDirectory(path, directory)))
						continue;
					if (project is MSBuildBasedProject msbuildProject && msbuildProject.AreWildcardItemsOutOfDate()) {
						await SD.MainThread.InvokeAsync(() => {
							if (watched == SD.ProjectService.CurrentSolution && watched.Projects.Contains(project))
								msbuildProject.CreateItemsListFromMSBuild();
						});
						changed.Add(project);
					} else if (paths.Count(path => IsMissingOrBack(project, path)) > 0) {
						changed.Add(project);
					}
				}
				await SD.MainThread.InvokeAsync(() => {
					if (watched == SD.ProjectService.CurrentSolution)
						MessageBus.Send(this, new ProjectFilesChangedMessageEventArgs(changed));
				});
			} catch (Exception ex) {
				// A project closed meanwhile, or a project file another program is still writing: its own watcher reloads it.
				LoggingService.Warn("Could not read the project items again after files changed outside the IDE. " + ex.Message);
			} finally {
				oneAtATime.Release();
			}
		}
	}
}
