using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;

namespace ICSharpCode.UnitTesting
{
	/// <summary>Lets the coding agents in the Chat window read the results of the last test run. It runs no tests.</summary>
	public sealed class UnitTestingChatTools : IChatToolSource
	{
		[Contribution]
		public static BrokeredServiceConfiguration Configuration { get; } =
			new(ChatToolService.Name, ChatToolService.Version, typeof(IChatToolSource), typeof(UnitTestingChatTools));

		const int MaxNames = 200;

		public Task<string> GetInstructionsAsync(CancellationToken cancellationToken) => Task.FromResult<string>(null);

		public Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<ChatTool>>(new[] {
				new ChatTool("test_results", "The results in the Unit Tests window: how many tests passed, failed or were skipped when they last ran in the IDE, and the names of the failed ones. 'error_list' has the failures' messages. It runs no tests.", ChatToolService.NoArguments),
			});

		public async Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken)
			=> name == "test_results"
				? await SD.MainThread.InvokeAsync(Results, DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false)
				: ChatToolService.Unknown(name);

		static ChatToolResult Results()
		{
			var service = SD.GetService<ITestService>();
			if (service?.OpenSolution == null)
				return ChatToolService.Error("No solution is open.");
			return ChatToolService.Json(Summarize(service.OpenSolution, service.IsRunningTests));
		}

		/// <summary>
		/// Counts the tests without tests of their own. A group that has not run is not opened: that would discover its tests,
		/// and nothing in it has a result.
		/// </summary>
		internal static TestSummary Summarize(ITest root, bool running)
		{
			int passed = 0, skipped = 0;
			var failed = new List<string>();
			void Visit(ITest test, string prefix)
			{
				if (test.Result == TestResultType.None && test != root && test.ParentProject != test)
					return;
				string name = test == root ? "" : prefix.Length == 0 ? test.DisplayName : prefix + "." + test.DisplayName;
				var nested = test.CanExpandNestedTests ? test.NestedTests : null;
				if (nested is { Count: > 0 }) {
					foreach (var child in nested)
						Visit(child, name);
				} else if (test.Result == TestResultType.Success) {
					passed++;
				} else if (test.Result == TestResultType.Failure) {
					failed.Add(name);
				} else if (test.Result == TestResultType.Ignored) {
					skipped++;
				}
			}
			Visit(root, "");
			return new TestSummary(running, passed, failed.Count, skipped, failed.Take(MaxNames).ToArray());
		}

		internal sealed record TestSummary(bool Running, int Passed, int Failed, int Skipped, IReadOnlyList<string> FailedTests);
	}
}
