#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Solution;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>Several assemblies as the projects of one new solution: ILSpy's SolutionWriter, with <see cref="ProjectExport"/> for each project.</summary>
	public static class SolutionExport
	{
		/// <param name="Name">The assembly's name, which its project gets.</param>
		public sealed record Source(string AssemblyFile, string Name, DecompilerSettings Settings, IReadOnlyList<string> Header, string? PdbFile = null);

		/// <param name="Projects">The project files that were written. The solution file is written only when there is one.</param>
		/// <param name="Failed">The assemblies no project could be written for, each with the reason.</param>
		/// <param name="Errors">What could not be decompiled inside the projects; the message stands in the file in its place.</param>
		public sealed record Result(IReadOnlyList<string> Projects, IReadOnlyList<string> Failed, IReadOnlyList<string> Errors);

		/// <summary>The name that two of the assemblies share, or null. Their projects would get the same folder.</summary>
		public static string? FindSameName(IEnumerable<Source> assemblies)
			=> assemblies.GroupBy(assembly => WholeProjectDecompiler.CleanUpDirectoryName(assembly.Name), StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1)?.First().Name;

		/// <summary>
		/// Writes the projects into folders beside the solution file. An assembly that fails does not stop the others. When it is canceled, the
		/// projects written so far are removed.
		/// </summary>
		public static async Task<Result> SaveAsync(IReadOnlyList<Source> assemblies, string solutionFile, IProgress<(int Index, DecompilationProgress Value)>? progress, CancellationToken cancellationToken)
		{
			if (FindSameName(assemblies) is { } name)
				throw new ArgumentException("Two assemblies are named " + name + ".", nameof(assemblies));
			string folder = Path.GetDirectoryName(Path.GetFullPath(solutionFile))!;
			var projects = new List<ProjectItem>();
			var failed = new List<string>();
			var errors = new List<string>();
			try {
				// One after the other: each export uses several threads itself.
				for (int i = 0; i < assemblies.Count; i++) {
					var assembly = assemblies[i];
					int index = i;
					try {
						var saved = await ProjectExport.SaveAsync(assembly.AssemblyFile, folder, assembly.Settings, assembly.Header,
							progress == null ? null : new Relay(value => progress.Report((index, value))), cancellationToken, assembly.PdbFile).ConfigureAwait(false);
						projects.Add(new ProjectItem(saved.ProjectFile, saved.Id.PlatformName, saved.Id.Guid, saved.Id.TypeGuid));
						errors.AddRange(saved.Errors.Select(error => assembly.Name + ": " + error));
					} catch (Exception ex) when (ex is not OperationCanceledException) {
						failed.Add(assembly.Name + ": " + ex.Message);
					}
				}
				cancellationToken.ThrowIfCancellationRequested();
				if (projects.Count > 0)
					await Task.Run(() => SolutionCreator.WriteSolutionFile(Path.GetFullPath(solutionFile), projects), cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				// ProjectExport writes only into folders that were empty or not there.
				foreach (var project in projects)
					Directory.Delete(Path.GetDirectoryName(project.FilePath)!, recursive: true);
				throw;
			}
			return new Result(projects.Select(project => project.FilePath).ToArray(), failed, errors);
		}

		sealed class Relay(Action<DecompilationProgress> report) : IProgress<DecompilationProgress>
		{
			public void Report(DecompilationProgress value) => report(value);
		}
	}

	/// <summary>ILSpy's "Save Code..." for several assemblies.</summary>
	[Contribution]
	public sealed class SaveSolutionCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.SaveSolution}") {
			Placements = [OpenAssemblyNode.MenuOfSeveral],
			InsertBefore = "OpenDevelop.AssemblyProjects.CloseAssemblyCommand",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var assemblies = OpenAssemblyNode.GetSelectedFolders(context)
				.Select(folder => OpenAssemblies.Items.FirstOrDefault(entry => FileUtility.IsEqualFileName(entry.Assembly.Folder, folder))?.Assembly).OfType<DecompiledAssembly>()
				.Select(assembly => new SolutionExport.Source(assembly.AssemblyFile, assembly.Name, assembly.Settings.Clone(), assembly.Header, OpenAssemblies.SelectedPdb(assembly.AssemblyFile))).ToArray();
			if (assemblies.Length == 0)
				return;
			if (SolutionExport.FindSameName(assemblies) is { } name) {
				await Extensibility.Shell().ShowPromptAsync(StringParser.Parse("${res:AssemblyProjects.SameName}", new StringTagPair("Name", name)), PromptOptions.ErrorConfirm, cancellationToken);
				return;
			}
			var options = new FileDialogOptions {
				// Without the extension, which the dialog adds: on macOS it adds one that it does not know a second time.
				InitialFileName = "Solution",
				Filters = new DialogFilters(new DialogFilter("Visual Studio Solution", ".sln")),
			};
			if (await Extensibility.Shell().ShowSaveAsFileDialogAsync(options, cancellationToken) is not { } solutionFile)
				return;
			string message;
			var icon = PromptOptions.ErrorConfirm;
			try {
				using var reporter = await Extensibility.Shell().StartProgressReportingAsync(Path.GetFileName(solutionFile), new ProgressReporterOptions(isWorkCancellable: true), cancellationToken);
				using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, reporter.CancellationToken);
				var result = await SolutionExport.SaveAsync(assemblies, solutionFile, new Progress(reporter, assemblies), linked.Token);
				var lines = new List<string>();
				if (result.Projects.Count > 0)
					lines.Add(StringParser.Parse("${res:AssemblyProjects.SavedSolution}", new StringTagPair("Path", solutionFile)));
				if (result.Errors.Count > 0)
					lines.Add(StringParser.Parse("${res:AssemblyProjects.SavedProjectErrors}", new StringTagPair("Count", result.Errors.Count.ToString())));
				lines.AddRange(result.Failed);
				foreach (string error in result.Errors)
					LoggingService.Warn($"Saving {solutionFile}: {error}");
				message = string.Join(Environment.NewLine, lines);
				if (result.Failed.Count == 0)
					icon = PromptOptions.OK;
			} catch (OperationCanceledException) {
				return;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				message = ex.Message;
			}
			await Extensibility.Shell().ShowPromptAsync(message, icon, cancellationToken);
		}

		sealed class Progress(ProgressReporter reporter, IReadOnlyList<SolutionExport.Source> assemblies) : IProgress<(int Index, DecompilationProgress Value)>
		{
			int percent = -1;

			public void Report((int Index, DecompilationProgress Value) done)
			{
				int now = (int)((done.Index + (double)done.Value.UnitsCompleted / Math.Max(1, done.Value.TotalUnits)) * 100 / assemblies.Count);
				if (Interlocked.Exchange(ref percent, now) != now)
					reporter.Report(new ProgressStatus(Math.Min(100, now), assemblies[done.Index].Name));
			}
		}
	}
}
