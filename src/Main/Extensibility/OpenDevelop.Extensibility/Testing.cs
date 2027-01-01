using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Testing
{
	/// <summary>Which projects a <see cref="TestProvider"/> serves: those whose project file has one of these extensions.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class TestProviderConfiguration
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="displayName">The test framework's name, such as <c>pytest</c>: the Unit Tests pad and its output show it.</param>
		/// <param name="projectExtensions">Project file extensions with their dot, such as <c>.pyproj</c>.</param>
		public TestProviderConfiguration(string displayName, params string[] projectExtensions)
		{
			if (string.IsNullOrWhiteSpace(displayName) || displayName.IndexOf(';') >= 0)
				throw new ArgumentException("A test provider needs a name.", nameof(displayName));
			if (projectExtensions == null || projectExtensions.Length == 0 || projectExtensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A test provider needs project file extensions that start with a dot, such as \".pyproj\".", nameof(projectExtensions));
			DisplayName = displayName;
			ProjectExtensions = projectExtensions.ToArray();
		}

		public string DisplayName { get; }

		public IReadOnlyList<string> ProjectExtensions { get; }

		/// <summary>
		/// File names, such as <c>pyproject.toml</c>, or extensions, such as <c>*.lpi</c>, that make a folder opened as a
		/// workspace (File &gt; Open &gt; Folder) a root of the Unit Tests pad when its top level has one; the provider then gets
		/// the folder's full path where it gets a project file's otherwise. Empty: folder workspaces get no tests from this provider.
		/// </summary>
		public IReadOnlyList<string> FolderMarkers {
			get => folderMarkers;
			init {
				if (value == null || value.Any(n => string.IsNullOrWhiteSpace(n) || n != System.IO.Path.GetFileName(n) || n is "." or ".." || n.IndexOf(';') >= 0))
					throw new ArgumentException("A folder marker is a file name, such as \"pyproject.toml\".", nameof(FolderMarkers));
				folderMarkers = value.ToArray();
			}
		}

		IReadOnlyList<string> folderMarkers = Array.Empty<string>();
	}

	/// <summary>
	/// Puts the tests of a kind of project into the IDE's Unit Tests pad, beside the .NET test projects: the pad shows the
	/// tree <see cref="DiscoverTestsAsync"/> returns, and its Run, Debug and Run Failed commands call
	/// <see cref="RunTestsAsync"/>. Visual Studio's extensibility has no test API (VS plugs frameworks into its test host
	/// instead), so this follows VS Code's testing API in Keystone's shape.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class TestProvider : ExtensionPart
	{
		public abstract TestProviderConfiguration TestProviderConfiguration { get; }

		/// <summary>
		/// The project's tests as a tree. The IDE asks when the pad first shows the project, after a build, on Refresh and after
		/// <see cref="TestingExtensibility.InvalidateTestsAsync"/>; a newer discovery cancels an older one.
		/// </summary>
		public abstract Task<IReadOnlyList<TestItem>> DiscoverTestsAsync(TestDiscoveryContext context, CancellationToken cancellationToken);

		/// <summary>
		/// Runs, or with <see cref="TestRunContext.Debug"/> debugs, the tests <see cref="TestRunContext.TestIds"/> names and
		/// reports each one to <see cref="TestRunContext.Results"/> as it finishes. Completes when the run ends; the pad's Stop
		/// cancels it. A selected test with no result when it ends is shown as failed.
		/// </summary>
		public abstract Task RunTestsAsync(TestRunContext context, CancellationToken cancellationToken);
	}

	/// <summary>The project whose tests to discover.</summary>
	/// <param name="ProjectPath">The project file's full path, or a folder workspace's (see <see cref="TestProviderConfiguration.FolderMarkers"/>).</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record TestDiscoveryContext(string ProjectPath);

	/// <summary>A run of some of a project's tests.</summary>
	/// <param name="ProjectPath">The project file's full path, or a folder workspace's.</param>
	/// <param name="TestIds">The <see cref="TestItem.Id"/>s to run, none of them inside another; empty for all of the project's tests.</param>
	/// <param name="Debug">Run them under the debugger.</param>
	/// <param name="Results">Where the results go.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record TestRunContext(string ProjectPath, IReadOnlyList<string> TestIds, bool Debug, ITestResultSink Results);

	/// <summary>What a <see cref="TestItem"/> is; it picks the item's place and icon in the tree.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum TestItemKind
	{
		Folder,
		File,
		Class,
		Method,
		/// <summary>One case of a parameterized test.</summary>
		Case,
	}

	/// <summary>A test, or a group of tests, of a <see cref="TestProvider"/>'s tree.</summary>
	/// <param name="Id">The provider's own address of the test, stable from one discovery to the next; the IDE does not read it.</param>
	/// <param name="Label">What the tree shows.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record TestItem(string Id, string Label, TestItemKind Kind)
	{
		/// <summary>The file Go to Definition opens; null for none.</summary>
		public string? FilePath { get; init; }

		/// <summary>The 1-based line in <see cref="FilePath"/>; 0 for its start.</summary>
		public int Line { get; init; }

		public IReadOnlyList<TestItem> Children { get; init; } = Array.Empty<TestItem>();
	}

	/// <summary>How a test ended.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum TestOutcome
	{
		Passed,
		Failed,
		Skipped,
		/// <summary>The test could not run (a setup or collection error); the tree shows it as failed.</summary>
		Errored,
	}

	/// <summary>The result of one test.</summary>
	/// <param name="TestId">The <see cref="TestItem.Id"/>. A test the tree lacks, such as a case made while running, is put under the
	/// item whose id is the longest start of this one.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record TestResultReport(string TestId, TestOutcome Outcome)
	{
		public TimeSpan? Duration { get; init; }

		/// <summary>Why it failed or was skipped.</summary>
		public string? Message { get; init; }

		public string? StackTrace { get; init; }

		/// <summary>Where it failed, for the Error List; null for the test's own place.</summary>
		public string? FilePath { get; init; }

		/// <summary>The 1-based line in <see cref="FilePath"/>.</summary>
		public int Line { get; init; }
	}

	/// <summary>Where a <see cref="TestProvider"/> reports a run.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface ITestResultSink
	{
		/// <summary>A test started.</summary>
		Task StartedAsync(string testId, CancellationToken cancellationToken);

		/// <summary>A test ended.</summary>
		Task ReportAsync(TestResultReport result, CancellationToken cancellationToken);

		/// <summary>Text the tests or the runner wrote, for the Output pad's Unit Tests category.</summary>
		Task OutputAsync(string text, CancellationToken cancellationToken);
	}

	/// <summary>The tests area of the IDE API.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class TestingExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal TestingExtensibility(OpenDevelopExtensibility extensibility) => this.extensibility = extensibility;

		/// <summary>
		/// The tests of <paramref name="projectPath"/> (a project file, or a folder workspace's path) changed, such as when a test
		/// file was saved: the IDE discovers them again.
		/// </summary>
		public Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken)
		{
			ArgumentException.ThrowIfNullOrEmpty(projectPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.InvalidateTestsAsync(projectPath, cancellationToken);
		}

		/// <summary>The sink of the run <paramref name="runId"/>, which reports to the IDE; for the IDE's dispatch of a run.</summary>
		internal static ITestResultSink CreateSink(IExtensibilityHost host, string runId) => new HostTestResultSink(host, runId);

		sealed class HostTestResultSink(IExtensibilityHost host, string runId) : ITestResultSink
		{
			public Task StartedAsync(string testId, CancellationToken cancellationToken)
			{
				ArgumentException.ThrowIfNullOrEmpty(testId);
				return host.ReportTestRunEventAsync(new TestRunEventInfo(runId, TestRunEventKind.Started) { TestId = testId }, cancellationToken);
			}

			public Task ReportAsync(TestResultReport result, CancellationToken cancellationToken)
			{
				ArgumentNullException.ThrowIfNull(result);
				ArgumentException.ThrowIfNullOrEmpty(result.TestId);
				return host.ReportTestRunEventAsync(new TestRunEventInfo(runId, TestRunEventKind.Result) {
					TestId = result.TestId,
					Outcome = result.Outcome,
					DurationMilliseconds = result.Duration?.TotalMilliseconds,
					Message = result.Message,
					StackTrace = result.StackTrace,
					FilePath = result.FilePath,
					Line = result.Line,
				}, cancellationToken);
			}

			public Task OutputAsync(string text, CancellationToken cancellationToken)
			{
				ArgumentNullException.ThrowIfNull(text);
				return host.ReportTestRunEventAsync(new TestRunEventInfo(runId, TestRunEventKind.Output) { Text = text }, cancellationToken);
			}
		}
	}

	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public static class TestingExtensibilityExtensions
	{
		/// <summary>The tests area of the IDE API.</summary>
		public static TestingExtensibility Testing(this OpenDevelopExtensibility extensibility)
		{
			ArgumentNullException.ThrowIfNull(extensibility);
			return new TestingExtensibility(extensibility);
		}
	}
}
