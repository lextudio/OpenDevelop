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
