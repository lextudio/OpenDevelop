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
	/// Projects pad and the language service.
	/// </summary>
	public sealed class ProjectFilesMonitor : IDisposable
	{
		static readonly TimeSpan delay = TimeSpan.FromMilliseconds(500);

		readonly IDisposable opened, closed;
		readonly SemaphoreSlim oneAtATime = new SemaphoreSlim(1);
		readonly HashSet<FileName> missing = new HashSet<FileName>();
		ISolution solution;
		ProjectDirectoryWatcher watcher;

		/// <summary>Main thread.</summary>
		public ProjectFilesMonitor()
		{
			opened = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe((_, e) => Watch(e.Solution));
			closed = MessageBus<SolutionClosedMessageEventArgs>.Subscribe((_, _) => Watch(null));
			if (SD.ProjectService.CurrentSolution is { } current)
				Watch(current);
		}

		public void Dispose()
		{
			opened.Dispose();
			closed.Dispose();
			Watch(null);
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
			var watched = solution;
			watcher = watched == null ? null : new ProjectDirectoryWatcher(watched.Projects.Select(p => p.Directory.ToString()).ToArray(),
				paths => OnChangedAsync(watched, paths).FireAndForget(), delay);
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
