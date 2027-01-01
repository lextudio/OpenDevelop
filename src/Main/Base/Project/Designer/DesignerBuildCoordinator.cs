using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Shared build gate for out-of-process designers. XAML is sent to a design host as source and
	/// does not by itself require a build; compiled controls and the application's dependency graph
	/// do. This class keeps that distinction out of individual WPF/WinUI front ends.
	/// </summary>
	public static class DesignerBuildCoordinator
	{
		static readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
		static readonly Dictionary<string, BuildStamp> successfulBuilds = new Dictionary<string, BuildStamp>(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, BuildStamp> failedBuilds = new Dictionary<string, BuildStamp>(StringComparer.OrdinalIgnoreCase);

		// What the last designer build of each project put into the Error List. Main thread, inside the gate.
		static readonly Dictionary<string, HashSet<BuildError>> reportedErrors = new Dictionary<string, HashSet<BuildError>>(StringComparer.OrdinalIgnoreCase);

		public static async Task<DesignerBuildResult> EnsureBuiltAsync(IProject project, bool requireRuntimeGraph = false, Action<string> report = null)
		{
			if (project == null)
				return new DesignerBuildResult(false, false, "No containing project.");
			var before = CreateStamp(project, requireRuntimeGraph);
			if (!before.HasOutput)
				return await BuildAsync(project, before, requireRuntimeGraph, report).ConfigureAwait(true);

			lock (successfulBuilds)
			{
				if (successfulBuilds.TryGetValue(before.Identity, out var previous) && previous.Equals(before))
					return new DesignerBuildResult(false, true, null);
				// A failed build for unchanged inputs is not retried on every design/source switch.
				if (failedBuilds.TryGetValue(before.Identity, out var failed) && failed.Equals(before))
					return new DesignerBuildResult(false, false, "The current design-build inputs failed previously.");
			}

			// The output can predate source/import/reference inputs even when this view has never
			// asked for a build. MSBuild remains the authority when we do build; this inexpensive
			// gate only avoids starting it for a known-current target graph.
			if (before.OutputUtc >= before.InputUtc)
			{
				lock (successfulBuilds) successfulBuilds[before.Identity] = before;
				return new DesignerBuildResult(false, true, null);
			}
			return await BuildAsync(project, before, requireRuntimeGraph, report).ConfigureAwait(true);
		}

		// Keep already-built display-binding add-ins binary-compatible while their callers are
		// rebuilt. The coordinator deliberately retains its normal current-output policy.
		public static Task<DesignerBuildResult> EnsureBuiltAsync(IProject project, bool requireRuntimeGraph, Action<string> report, bool allowStaleOutput)
			=> EnsureBuiltAsync(project, requireRuntimeGraph, report);

		static async Task<DesignerBuildResult> BuildAsync(IProject project, BuildStamp requested, bool requireRuntimeGraph, Action<string> report)
		{
			await gate.WaitAsync().ConfigureAwait(true);
			try
			{
				// A waiting designer may now observe the output a previous designer built.
				var current = CreateStamp(project, requireRuntimeGraph);
				if (current.HasOutput && current.OutputUtc >= current.InputUtc)
				{
					lock (successfulBuilds) successfulBuilds[current.Identity] = current;
					return new DesignerBuildResult(false, true, null);
				}
				// BuildOptions.BuildOnExecute is normally read only by Commands.BuildBeforeExecute
				// (the F5/Run build-before-launch gate). An automated journey that sets it to
				// DoNotBuild - e.g. an integration test isolating keyboard/debugger/Hot Reload
				// coverage from build-before-run responsiveness - expects NO build to happen at
				// all for the duration, but opening a designer-backed document used to start this
				// coordinator's own build regardless, silently consuming the run's time budget.
				// Honor the same override here: report the existing (possibly stale) output as
				// unusable rather than starting a real build behind the caller's back.
				if (BuildOptions.BuildOnExecute == BuildDetection.DoNotBuild)
					return new DesignerBuildResult(false, current.HasOutput, current.HasOutput ? null : "Designer build skipped (BuildOnExecute=DoNotBuild) and no prior output exists.");
				report?.Invoke(string.Format(ResourceText.Get("Designer.Status.Building", "Building {0} for the designer…"), project.Name));
				var options = new BuildOptions(BuildTarget.Build) { IsStartedByDesigner = true };
				// Uno's resource injector is deliberately isolated in an MSBuild task host. On macOS
				// that host can be unavailable even though the selected SDK can compile and emit the
				// assembly (MSB4216). A designer consumes the compiled graph and source markup, not the
				// packaged/injected resources, so request Uno's supported design-time build path instead.
				if (XamlFrameworkDetector.DetectProjectFile(project.FileName.ToString()).Kind == XamlFrameworkKind.Uno)
					options.GlobalAdditionalProperties["DesignTimeBuild"] = "true";
				var results = await BuildAsync(project, options).ConfigureAwait(true);
				var after = CreateStamp(project, requireRuntimeGraph);
				if (results.Result == BuildResultCode.Success && after.HasOutput)
				{
					lock (successfulBuilds) {
						successfulBuilds[after.Identity] = after;
						failedBuilds.Remove(after.Identity);
					}
					return new DesignerBuildResult(true, true, null);
				}
				lock (successfulBuilds) failedBuilds[requested.Identity] = requested;
				return new DesignerBuildResult(true, false, DescribeBuildFailure(results));
			}
			finally { gate.Release(); }
		}

		static async Task<BuildResults> BuildAsync(IProject project, BuildOptions options)
		{
			// The build service refuses a second build; the one that runs is then the user's.
			if (SD.BuildService.IsBuilding)
				return await SD.BuildService.BuildAsync(project, options).ConfigureAwait(true);
			BuildResults results = null;
			// This build reports the project's errors anew. Those of the designer's build before it would stay for
			// good, also after they are mended: only the Build commands clear the Error List. The errors of the user's own
			// build are not touched.
			if (reportedErrors.Remove(project.FileName.ToString(), out var reported))
				TaskService.RemoveBuildErrors(reported.Contains);
			StartAfterDesignerBuild.Instance.BuildStarts();
			try {
				results = await SD.BuildService.BuildAsync(project, options).ConfigureAwait(true);
				reportedErrors[project.FileName.ToString()] = new HashSet<BuildError>(results.Errors, ReferenceEqualityComparer.Instance);
				return results;
			} finally {
				var start = StartAfterDesignerBuild.Instance.BuildEnded(SD.ProjectService.CurrentSolution, results is null or { Result: BuildResultCode.Cancelled });
				if (start != null)
					SD.MainThread.InvokeAsyncAndForget(start);
			}
		}

		/// <summary>The sentence a designer shows when its build fails: the result code, then the first errors
		/// the build reported (a bare "Build returned Error." hid the one line - a failed NuGet restore, a
		/// missing SDK - that explains it).</summary>
		public static string DescribeBuildFailure(BuildResults results)
		{
			const int shown = 3;
			var errors = results.Errors.Where(error => !error.IsWarning && !error.IsMessage).ToList();
			var text = "Build returned " + results.Result + ".";
			if (errors.Count == 0)
				return text;
			// UNOB0005 is otherwise easy to mistake for a designer failure: it is emitted while
			// MSBuild evaluates the Uno project, before the Uno child can be started. Put the
			// actionable category first while retaining Uno's diagnostic (and its versions) below.
			if (errors.Any(error => string.Equals(error.ErrorCode, "UNOB0005", StringComparison.OrdinalIgnoreCase)
				|| error.ErrorText.Contains("Uno.WinUI must match the version of the Uno.Sdk", StringComparison.OrdinalIgnoreCase)))
				text += " Uno SDK/Uno.WinUI version mismatch (UNOB0005): align the Uno.Sdk and Uno.WinUI versions, restore the project, then reopen the designer.";
			if (errors.Any(error => string.Equals(error.ErrorCode, "MSB4216", StringComparison.OrdinalIgnoreCase)
				|| error.ErrorText.Contains("could not create or connect to a task host", StringComparison.OrdinalIgnoreCase)))
				text += " .NET SDK task-host failure (MSB4216): this project build could not start the task host for its requested architecture. Select the intended installed SDK in Tools > Options > .NET SDK (or clear the selection to use this session's startup SDK), then rebuild the project.";
			var lines = errors.Take(shown).Select(error => (string.IsNullOrEmpty(error.ErrorCode) ? "" : error.ErrorCode + ": ") + error.ErrorText.Trim());
			return text + " " + string.Join(" | ", lines) + (errors.Count > shown ? " (+" + (errors.Count - shown) + " more; see the Build output)" : "");
		}

		static BuildStamp CreateStamp(IProject project, bool requireRuntimeGraph)
		{
			// The remote Roslyn workspace is the authority for unsaved editor-buffer changes. Its
			// revision invalidates only our cheap decision cache; it does NOT by itself demand a
			// build, because an unsaved C#/VB buffer cannot safely become an assembly yet.
			long roslynRevision;
			try { roslynRevision = SD.GetService<ICSharpCode.SharpDevelop.LanguageServices.ILanguageService>()?.GetWorkspaceRevision() ?? 0; }
			catch { roslynRevision = 0; }
			var output = project.OutputAssemblyFullPath ?? "";
			var configuration = project.ParentSolution?.ActiveConfiguration.ToString() ?? "";
			var targetFramework = (project as MSBuildBasedProject)?.GetEvaluatedProperty("TargetFramework") ?? "";
			var runtimeIdentifier = (project as MSBuildBasedProject)?.GetEvaluatedProperty("RuntimeIdentifier") ?? "";
			var identity = project.FileName + "|" + configuration + "|" + targetFramework + "|" + runtimeIdentifier + "|" + output + "|" + requireRuntimeGraph;
			var inputs = new List<string>();
			CollectInputs(project, inputs, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
			var inputUtc = inputs.Where(path => !string.IsNullOrEmpty(path)).Select(LastWriteUtc).DefaultIfEmpty(DateTime.MinValue).Max();
			var artifacts = new[] { output, CompilableProject.GetFileBesideOutput(output, ".deps.json"), CompilableProject.GetFileBesideOutput(output, ".runtimeconfig.json") };
			var requiredArtifacts = requireRuntimeGraph ? artifacts : artifacts.Take(1);
			var hasOutput = !string.IsNullOrEmpty(output) && requiredArtifacts.All(File.Exists);
			var outputUtc = artifacts.Where(File.Exists).Select(LastWriteUtc).DefaultIfEmpty(DateTime.MinValue).Min();
			return new BuildStamp(identity, inputUtc, outputUtc, hasOutput, roslynRevision);
		}

		static void CollectInputs(IProject project, List<string> inputs, HashSet<string> visited)
		{
			var projectFile = project.FileName?.ToString();
			if (string.IsNullOrEmpty(projectFile) || !visited.Add(projectFile))
				return;
			inputs.Add(projectFile);
			var msbuild = project as MSBuildBasedProject;
			if (msbuild == null)
				return;
			inputs.AddRange(SplitPaths(msbuild.GetEvaluatedProperty("MSBuildAllProjects")));
			inputs.Add(msbuild.GetEvaluatedProperty("ProjectAssetsFile"));
			inputs.AddRange(project.GetItemsOfType(ItemType.Compile).Select(item => item.FileName?.ToString()));
			foreach (var reference in project.GetItemsOfType(ItemType.ProjectReference))
			{
				var referenceFile = reference.FileName?.ToString();
				inputs.Add(referenceFile);
				if (!string.IsNullOrEmpty(referenceFile))
				{
					var referencedProject = SD.ProjectService.FindProjectContainingFile(FileName.Create(referenceFile));
					if (referencedProject != null)
						CollectInputs(referencedProject, inputs, visited);
				}
			}
		}

		static IEnumerable<string> SplitPaths(string value) => (value ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
		static DateTime LastWriteUtc(string path) { try { return File.GetLastWriteTimeUtc(path); } catch { return DateTime.MinValue; } }
		readonly record struct BuildStamp(string Identity, DateTime InputUtc, DateTime OutputUtc, bool HasOutput, long RoslynRevision);
	}

	public readonly record struct DesignerBuildResult(bool BuildStarted, bool IsUsable, string Error);
}
