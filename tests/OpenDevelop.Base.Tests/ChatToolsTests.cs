using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.UnitTesting;
using Xunit;

namespace OpenDevelop.Base.Tests
{
	/// <summary>What the IDE's tools for the Chat agents answer with.</summary>
	public class ChatToolsTests
	{
		[Theory]
		[InlineData(10, 5, null, null, 1, 10)]          // all of a short document
		[InlineData(1000, 500, null, null, 300, 699)]   // around the caret
		[InlineData(1000, 990, null, null, 601, 1000)]  // the caret near the end still gives a full part
		[InlineData(1000, 1, 50, 60, 50, 60)]
		[InlineData(1000, 1, 50, null, 50, 449)]
		[InlineData(1000, 1, null, 900, 501, 900)]
		[InlineData(1000, 1, 1, 1000, 1, 400)]
		[InlineData(10, 1, 50, 60, 10, 10)]             // outside the document
		[InlineData(10, 1, -5, 0, 1, 1)]
		[InlineData(10, 1, 8, 3, 8, 8)]
		public void Lines_stay_within_the_document_and_the_limit(int count, int caret, int? first, int? last, int from, int to)
		{
			Assert.Equal((from, to), ShellChatTools.Lines(count, caret, first, last));
		}

		sealed class Node : TestBase
		{
			readonly Node[] children;

			public Node(string name, TestResultType result, params Node[] children)
			{
				DisplayName = name;
				this.children = children;
				Result = result;
			}

			public override string DisplayName { get; }
			public override ITestProject ParentProject => null;
			public bool WasOpened { get; private set; }

			protected override TestCollection InitializeNestedTests()
			{
				WasOpened = true;
				var tests = new TestCollection();
				foreach (var child in children)
					tests.Add(child);
				return tests;
			}

			protected override void OnNestedTestsInitialized()
			{
			}
		}

		[Fact]
		public void Test_results_count_the_single_tests_and_open_no_group_that_has_not_run()
		{
			var notRun = new Node("Other", TestResultType.None, new Node("X", TestResultType.None));
			var root = new Node("Solution", TestResultType.Failure,
				new Node("App", TestResultType.Failure,
					new Node("Math", TestResultType.Failure,
						new Node("Adds", TestResultType.Success),
						new Node("Divides", TestResultType.Failure),
						new Node("Later", TestResultType.Ignored),
						new Node("New", TestResultType.None))),
				notRun);

			var summary = UnitTestingChatTools.Summarize(root, false);

			Assert.Equal((1, 1, 1), (summary.Passed, summary.Failed, summary.Skipped));
			Assert.Equal("App.Math.Divides", Assert.Single(summary.FailedTests));
			Assert.False(notRun.WasOpened);
		}
	}
}
