using System.Linq;
using ICSharpCode.UnitTesting;
using ICSharpCode.UnitTesting.Mtp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What test programs with xunit.v3 3.2.2 and MSTest 4.2.3 wrote to their console.</summary>
public sealed class TestHostOutputTests
{
	const string XunitRunner = """
		  Starting:    x
		    N.Sums.Skipped [SKIP]
		      later
		    N.Sums.Row(n: 2) [FAIL]
		      System.InvalidOperationException : two
		lines
		      Stack Trace:
		        C:\T2\T.cs(10,0): at N.Sums.Check(Int32 n)
		        /src/T.cs(9,0): at N.Sums.Row(Int32 n)
		           at InvokeStub_Sums.Row(Object, Span`1)
		    N.Sums.Bad [FAIL]
		      Assert.Equal() Failure: Values differ
		      Expected: 3
		      Actual:   2
		      Stack Trace:
		        C:\T2\T.cs(7,0): at N.Sums.Bad()
		  Finished:    x (ID = 'fb21')
		=== TEST EXECUTION SUMMARY ===
		   x  Total: 5, Errors: 0, Failed: 2, Skipped: 1, Not Run: 0, Time: 0.491s
		""";

	const string Platform = """
		failed Bad (31ms)
		  Assert.AreEqual failed. Expected:<3>. Actual:<2>.
		    at N.Sums.Bad() in C:\T2\T.cs:7
		    at System.Reflection.MethodBaseInvoker.InvokeWithNoArgs(Object obj, BindingFlags invokeAttr)
		failed Row (2) (1s 002ms)
		  Test method N.Sums.Row threw exception:
		  System.InvalidOperationException: two
		  lines
		    at N.Sums.Check(Int32 n) in C:\T2\T.cs:10
		    at N.Sums.Row(Int32 n) in C:\T2\T.cs:9

		skipped Skipped (0ms)
		  later

		Test run summary: Failed! - C:\T2\ms.dll (net11.0|x64)
		  total: 5
		""";

	[Fact]
	public void The_xunit_runner_gives_message_and_stack_of_each_test()
	{
		var entries = TestHostOutput.Read(XunitRunner);
		Assert.Equal(["N.Sums.Skipped", "N.Sums.Row(n: 2)", "N.Sums.Bad"], entries.Select(e => e.Name));

		var bad = TestHostOutput.Find(entries, "N.Sums.Bad");
		Assert.Equal(TestResultType.Failure, bad.ResultType);
		Assert.Equal(["Assert.Equal() Failure: Values differ", "Expected: 3", "Actual:   2"], bad.Message.Split(["\r\n", "\n"], default));
		Assert.Equal(@"   at N.Sums.Bad() in C:\T2\T.cs:line 7", bad.StackTrace);

		var row = TestHostOutput.Find(entries, "N.Sums.Row");
		Assert.EndsWith("lines", row.Message);
		Assert.Contains("at N.Sums.Row(Int32 n) in /src/T.cs:line 9", row.StackTrace);

		var skipped = TestHostOutput.Find(entries, "N.Sums.Skipped");
		Assert.Equal((TestResultType.Ignored, "later"), (skipped.ResultType, skipped.Message));
		Assert.Null(TestHostOutput.Find(entries, "N.Sums.Good"));
	}

	[Fact]
	public void Microsoft_Testing_Platform_gives_message_and_stack_of_each_test()
	{
		var entries = TestHostOutput.Read(Platform.Replace("\n", "\r\n"));
		Assert.Equal(["Bad", "Row (2)", "Skipped"], entries.Select(e => e.Name));

		var bad = TestHostOutput.Find(entries, "N.Sums.Bad");
		Assert.Equal("Assert.AreEqual failed. Expected:<3>. Actual:<2>.", bad.Message);
		Assert.StartsWith(@"   at N.Sums.Bad() in C:\T2\T.cs:line 7", bad.StackTrace);
		Assert.Contains(@"C:\T2\T.cs:line 10", TestHostOutput.Find(entries, "N.Sums.Row").StackTrace);
		Assert.Equal(TestResultType.Ignored, TestHostOutput.Find(entries, "N.Sums.Skipped").ResultType);
		// A test of the same name in another class
		Assert.Null(TestHostOutput.Find(entries, "N.Others.Bad"));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("The program writes: failed to open (twice)\nTest run summary: Passed!")]
	public void Other_output_lists_no_test(string text) => Assert.Empty(TestHostOutput.Read(text));
}
