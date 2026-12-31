using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ICSharpCode.UnitTesting;
using ICSharpCode.UnitTesting.Mtp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The class a test belongs to in the Unit Tests pad, from what NUnit's test hosts report.</summary>
public sealed class NUnitTestTreeTests
{
	// As NUnit3TestAdapter 5.2.0 reports a test: no location, and a display name without the class.
	static MtpTestNode Node(string fullName, string displayName) => MtpTestNode.FromJson(JsonSerializer.SerializeToElement(new Dictionary<string, object?> {
		["uid"] = fullName, ["display-name"] = displayName, ["vstest.TestCase.FullyQualifiedName"] = fullName, ["node-type"] = "action", ["execution-state"] = "discovered",
	}));

	[Theory]
	[InlineData("Tests.Fails", "Fails", "Tests")]
	[InlineData("A.B.Tests.Same", "Same", "A.B.Tests")]
	[InlineData("A.B.Tests+Inner.Same", "Same", "A.B.Tests+Inner")]
	[InlineData("Tests.Data(1,\"a.b(c)\")", "Data(1,\"a.b(c)\")", "Tests")]
	[InlineData("Fix(\"p.q\").Same", "Same", "Fix")]
	[InlineData("Gen<Int32>.My own name.", "My own name.", "Gen")]
	[InlineData("A.Tests.Adds", "A.Tests.Adds", "A.Tests")]
	[InlineData("Fails", "Fails", null)]
	public void TheClassComesFromTheFullName(string fullName, string displayName, string? expected)
		=> Assert.Equal(expected, Node(fullName, displayName).DeclaringType);

	// The class stood in the tree under the name of its test, "Fails".
	[Theory]
	[InlineData(true)]
	[InlineData(false)] // the tree has the classes of the source scan already
	public void AClassWithoutNamespace_IsANodeWithItsTests(bool firstFill)
	{
		var project = (MtpTestProject)RuntimeHelpers.GetUninitializedObject(typeof(MtpTestProject));
		var tree = new TestCollection();
		MtpTestNode[] reported = [Node("Tests.Fails", "Fails"), Node("Tests.Passes", "Passes"), Node("Shop.PriceTests.Adds", "Adds")];
		if (firstFill) {
			MtpTestTreeBuilder.BuildTree(project, tree, reported, "net11.0");
		} else {
			MtpTestTreeBuilder.BuildTree(project, tree, [Node("Tests.Fails", "Tests.Fails")], "net11.0");
			MtpTestTreeBuilder.UpdateTree(project, tree, reported, "net11.0", confirmed: true);
		}

		var tests = Assert.Single(tree.OfType<MtpTestClass>());
		Assert.Equal("Tests", tests.DisplayName);
		Assert.Equal(["Fails", "Passes"], tests.NestedTests.Select(test => test.DisplayName));
		var shop = Assert.Single(tree.OfType<TestNamespace>());
		Assert.Equal("PriceTests", Assert.Single(shop.NestedTests).DisplayName);
	}

	// As version 6.4.0 reports it: with a location.
	static MtpTestNode Located(string type, string method) => MtpTestNode.FromJson(JsonSerializer.SerializeToElement(new Dictionary<string, object?> {
		["uid"] = type + "." + method, ["display-name"] = method, ["location.type"] = type, ["location.method"] = method, ["node-type"] = "action", ["execution-state"] = "discovered",
	}));

	static MtpTestNode Finished(MtpTestNode node, string state)
	{
		var values = JsonSerializer.Deserialize<Dictionary<string, object?>>(node.RawJson)!;
		values["execution-state"] = state;
		return MtpTestNode.FromJson(JsonSerializer.SerializeToElement(values));
	}

	// Of two tests "Same" only one was reported, and its result went to the first of the tree.
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void TestsOfTheSameName_KeepTheirOwnResults(bool located)
	{
		var project = (MtpTestProject)RuntimeHelpers.GetUninitializedObject(typeof(MtpTestProject));
		var tree = new TestCollection();
		string[] types = ["A.FirstTests", "A.SecondTests", "A.SecondTests+Inner"];
		var nodes = types.Select(type => located ? Located(type, "Same") : Node(type + ".Same", "Same")).ToArray();
		MtpTestTreeBuilder.BuildTree(project, tree, nodes, "net11.0");
		var runner = new MtpTestRunner(project, new TestExecutionOptions());
		var results = new List<MtpTestResult>();
		runner.TestFinished += (_, e) => results.Add((MtpTestResult)e.Result);
		var reported = new Dictionary<(string, string), MtpTestNode>();

		// Each result comes while the tests run and once more at the end.
		for (int i = 0; i < 2; i++)
			foreach (var (node, state) in nodes.Zip(["passed", "failed", "skipped"]))
				runner.ReportOnce(reported, "net11.0", Finished(node, state), System.IO.TextWriter.Null);

		Assert.Equal([TestResultType.Success, TestResultType.Failure, TestResultType.Ignored], results.Select(result => result.ResultType));
		var found = results.Select(result => MtpTestProject.FindTestMethod(tree, "net11.0", "Same", result.Node)!).ToArray();
		Assert.Equal(types.Select(type => type + ".Same"), found.Select(method => method.Uid));
		// What the debugger looks for in the output of the test host.
		Assert.Equal(types.Select(type => type + ".Same"), found.Select(method => method.FullyQualifiedName));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AResult_FindsTheTestOfTheSourceScan_InItsClass(bool located)
	{
		var project = (MtpTestProject)RuntimeHelpers.GetUninitializedObject(typeof(MtpTestProject));
		var tree = new TestCollection();
		MtpTestNode Scanned(string type) => MtpTestNode.FromJson(JsonSerializer.SerializeToElement(new Dictionary<string, object?> {
			["uid"] = "", ["display-name"] = "Same", ["location.type"] = type, ["location.method"] = "Same", ["node-type"] = "action",
		}));
		MtpTestTreeBuilder.BuildTree(project, tree, [Scanned("A.FirstTests"), Scanned("A.SecondTests")], "net11.0");
		var result = Finished(located ? Located("A.SecondTests", "Same") : Node("A.SecondTests.Same", "Same"), "failed");

		Assert.Equal("A.SecondTests", MtpTestProject.FindTestMethod(tree, "net11.0", "Same", result)!.Node.LocationType);
		Assert.True(MtpTestRunner.HasReportedCase(Scanned("A.SecondTests"), [result]));
		Assert.False(MtpTestRunner.HasReportedCase(Scanned("A.FirstTests"), [result]));
	}

	// The toolbar's button answered "No tests to run.".
	[Fact]
	public void RunTestsOfTheToolbar_RunsTheSolution_WhileNothingIsSelected()
	{
		var solution = StartKeyTests.Fake<ITestSolution>.Make(_ => null);
		var selected = new MtpTestClass(null!, "PriceTests");

		Assert.Same(solution, Assert.Single(RunSelectedTestToolBarCommand.TestsToRun(solution, [])));
		Assert.Same(selected, Assert.Single(RunSelectedTestToolBarCommand.TestsToRun(solution, [selected])));
		Assert.Empty(RunSelectedTestToolBarCommand.TestsToRun(null!, []));
	}
}
