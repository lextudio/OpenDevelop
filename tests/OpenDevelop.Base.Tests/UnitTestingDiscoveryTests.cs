using System.Text.Json;
using ICSharpCode.UnitTesting;
using ICSharpCode.UnitTesting.Mtp;
using ICSharpCode.UnitTesting.Simple;
using OpenDevelop.Extensibility.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class UnitTestingDiscoveryTests
{
    [Fact]
    public void ApproximateScannerOnlyScansFilesProvidedByEvaluatedCompileItems()
    {
        var directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-UnitTesting-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var included = Path.Combine(directory, "IncludedTests.cs");
            var excluded = Path.Combine(directory, "ExcludedTests.cs");
            File.WriteAllText(included, "class IncludedTests { [Xunit.Fact] public void Included() {} }");
            File.WriteAllText(excluded, "class ExcludedTests { [Xunit.Fact] public void Excluded() {} }");

            var candidates = RoslynTestScanner.ScanFiles(new[] { included });

            Assert.Single(candidates);
            Assert.Equal("IncludedTests.Included", candidates[0].DisplayName);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DiscoveryRefreshReplacesSyntheticNodeUidOnReusedMethod()
    {
        var approximate = CreateNode(string.Empty);
        var discovered = CreateNode("real-mtp-uid");
        var method = new MtpTestMethod(null!, approximate, "net10.0");

        method.UpdateNode(discovered);

        Assert.Equal("real-mtp-uid", method.Uid);
        Assert.Same(discovered, method.Node);
    }

    [Fact]
    public void ATheoryRunBeforeItsDiscovery_HasTheResultsOfItsRows()
    {
        static MtpTestNode Result(string type, string? method, string displayName) => MtpTestNode.FromJson(JsonSerializer.SerializeToElement(
            new Dictionary<string, object?> { ["uid"] = "u", ["display-name"] = displayName, ["node-type"] = "action", ["execution-state"] = "passed",
                ["location.type"] = method == null ? null : type, ["location.method"] = method }));
        var approximate = CreateNode(string.Empty, "Tests.Outer.Sample");

        Assert.True(MtpTestRunner.HasReportedCase(approximate, [Result("Tests.Outer+Sample", "Works(System.Int32)", "Tests.Outer+Sample.Works(x: 1)")]));
        Assert.True(MtpTestRunner.HasReportedCase(approximate, [Result("", null, "Works(1.5)")]));
        Assert.False(MtpTestRunner.HasReportedCase(approximate, [Result("Tests.Other", "Works", "Tests.Other.Works")]));
        Assert.False(MtpTestRunner.HasReportedCase(approximate, []));
        Assert.False(MtpTestRunner.HasReportedCase(CreateNode("real"), [Result("Tests.Sample", "Works", "other name")]));
    }

    // UnitTest1 of the template, replaced by another class: it stayed in the tree, and each run made it red.
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a scan of the sources only
    public void AClassThatTheTestHostNoLongerReports_LeavesTheTree(bool confirmed)
    {
        var project = (MtpTestProject)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MtpTestProject));
        var tree = new TestCollection();
        MtpTestNode[] before = [CreateNode("1", "Shop.UnitTest1", null, "a"), CreateNode("2", "Shop.Kept", null, "b"), CreateNode("3", "Old.Deep.Gone", null, "c"), CreateNode("4", "Bare", null, "d")];
        MtpTestTreeBuilder.BuildTree(project, tree, before, "net11.0");
        var kept = Classes(tree).Single(c => c.DisplayName == "Kept");

        MtpTestTreeBuilder.UpdateTree(project, tree, [before[1], CreateNode("5", "PriceTests", null, "e")], "net11.0", confirmed);

        Assert.Equal(confirmed ? ["Kept", "PriceTests"] : ["Bare", "Gone", "Kept", "PriceTests", "UnitTest1"], Classes(tree).Select(c => c.DisplayName).Order(StringComparer.Ordinal));
        Assert.Equal(confirmed ? 1 : 2, tree.OfType<TestNamespace>().Count());
        Assert.Same(kept, Classes(tree).Single(c => c.DisplayName == "Kept"));

        static IEnumerable<MtpTestClass> Classes(TestCollection tests)
            => tests.OfType<MtpTestClass>().Concat(tests.OfType<TestNamespace>().SelectMany(ns => Classes(ns.NestedTests)));
    }

    [Fact]
    public void ATestThatWasRemoved_IsNotKnownToTheTestHost()
    {
        MtpTestNode[] discovered = [CreateNode("1", "Tests.Sample")];

        Assert.True(MtpTestRunner.IsKnown(CreateNode("1"), discovered));
        Assert.False(MtpTestRunner.IsKnown(CreateNode("2"), discovered));
        // Before the discovery a test has no uid, only its place in the source.
        Assert.True(MtpTestRunner.IsKnown(CreateNode(string.Empty, "Tests.Sample"), discovered));
        Assert.False(MtpTestRunner.IsKnown(CreateNode(string.Empty, "Tests.UnitTest1"), discovered));
    }

    // The editor knows a method as "Type.Method()" in a file; the test host reports it with its namespace.
    [Fact]
    public void TestLens_FindsTheTestOfAMethod_InANamespace_AndByFile()
    {
        static MtpTestMethod Method(string type, string? file) => new(null!, CreateNode("u", type, file), "net10.0");
        static ICSharpCode.UnitTesting.TestCodeLensProvider.TestKey Key(string name) => new(name, "/a/Sample.cs", null);
        var other = Method("Other.Sample", "/b/Sample.cs");
        var here = Method("Tests.Sample", "/a/Sample.cs");
        var nested = Method("Tests.Outer+Inner", null);
        var longer = Method("Tests.MySample", "/a/Sample.cs");
        var all = new[] { longer, other, here, nested };

        Assert.Same(here, ICSharpCode.UnitTesting.TestCodeLensProvider.FindTest(all, Key("Sample.Works")));
        Assert.Same(here, ICSharpCode.UnitTesting.TestCodeLensProvider.FindTest(all, Key("Sample.Works(Int32, String)")));
        Assert.Same(nested, ICSharpCode.UnitTesting.TestCodeLensProvider.FindTest(all, Key("Inner.Works")));
        Assert.Same(other, ICSharpCode.UnitTesting.TestCodeLensProvider.FindTest(new[] { longer, other }, Key("Sample.Works")));
        Assert.Null(ICSharpCode.UnitTesting.TestCodeLensProvider.FindTest(all, Key("Sample.Fails")));
    }

    // A theory's cases, once run, are one test each with the method's name; the lens sums them up and lists each.
    [Fact]
    public void TestLens_ListsATheorysCases_AndSumsUpTheirResults()
    {
        static MtpTestMethod Case(string args, string framework = "net10.0")
            => new(null!, CreateNode("u" + args + framework, "Tests.Sample", "/a/Sample.cs", "Tests.Sample.Works(" + args + ")"), framework);
        var one = Case("a: 1");
        var two = Case("a: 2");
        var three = Case("a: 3");
        var otherFramework = Case("a: 1", "net11.0");
        var key = new ICSharpCode.UnitTesting.TestCodeLensProvider.TestKey("Sample.Works(Int32)", "/a/Sample.cs", null);

        // Each case once: the first framework's, not the same cases again for another.
        var cases = ICSharpCode.UnitTesting.TestCodeLensProvider.FindCases(new[] { one, two, otherFramework, three }, key);
        Assert.Equal(new[] { one, two, three }, cases);
        Assert.Equal("(a: 2)", ICSharpCode.UnitTesting.TestCodeLensProvider.CaseTitle(two));

        Assert.Equal(TestResultType.None, ICSharpCode.UnitTesting.TestCodeLensProvider.Summary(cases));
        one.SetResult(TestResultType.Success);
        two.SetResult(TestResultType.Success);
        Assert.Equal(TestResultType.None, ICSharpCode.UnitTesting.TestCodeLensProvider.Summary(cases)); // one not run yet
        three.SetResult(TestResultType.Ignored);
        Assert.Equal(TestResultType.Success, ICSharpCode.UnitTesting.TestCodeLensProvider.Summary(cases));
        // One failed case fails the method, however many passed.
        two.SetResult(TestResultType.Failure);
        Assert.Equal(TestResultType.Failure, ICSharpCode.UnitTesting.TestCodeLensProvider.Summary(cases));
    }

    // The F# language server reports a module's let-bound functions, where F# tests usually live, as fields, and its
    // outline is flat: the lens key is the bare function name, e.g. "adds two numbers" for ``adds two numbers``.
    [Fact]
    public void TestLens_CoversFSharpModuleFunctions()
    {
        Assert.True(TestCodeLensProvider.CanBeTest(CodeElementKind.KnownValues.Method));
        Assert.True(TestCodeLensProvider.CanBeTest(CodeElementKind.KnownValues.Field));
        Assert.False(TestCodeLensProvider.CanBeTest(CodeElementKind.KnownValues.Property));
        Assert.False(TestCodeLensProvider.CanBeTest(CodeElementKind.KnownValues.Type));

        var moduleFunction = new MtpTestMethod(null!, CreateNode("u1", "Calculator.Tests", "/a/Tests.fs",
            "Calculator.Tests.adds two numbers", "adds two numbers"), "net10.0");
        var classMember = new MtpTestMethod(null!, CreateNode("u2", "Calculator.Tests+CalculatorTests", "/a/Tests.fs",
            "Calculator.Tests+CalculatorTests.AddsZero", "AddsZero"), "net10.0");
        var all = new[] { moduleFunction, classMember };
        static TestCodeLensProvider.TestKey Key(string name) => new(name, "/a/Tests.fs", null);

        Assert.Same(moduleFunction, TestCodeLensProvider.FindTest(all, Key("adds two numbers")));
        Assert.Same(classMember, TestCodeLensProvider.FindTest(all, Key("AddsZero")));
        Assert.Null(TestCodeLensProvider.FindTest(all, Key("two numbers")));
    }

    // xUnit v3 and MSTest report the line of the test attribute ([CallerLineNumber]); the jump lands on the method itself.
    [Fact]
    public void MtpTestNode_ReadsTheReportedLine()
    {
        Assert.Equal(14, CreateNode("u", lineStart: 14).LocationLineStart);
        Assert.Null(CreateNode("u").LocationLineStart);
        Assert.Null(CreateNode("u", lineStart: 0).LocationLineStart);
    }

    static readonly string[] FSharpTests = {
        "module Calculator.Tests",          // 1
        "",
        "open Xunit",
        "",
        "let add a b = a + b",               // 5
        "",
        "[<Fact>]",
        "let ``adds two numbers`` () = Assert.Equal(3, add 1 2)",
        "",
        "type Helper() =",                   // 10
        "    member _.AddsZero() = ()",
        "",
        "type CalculatorTests() =",
        "    [<Fact>]",
        "    member _.AddsZero() = Assert.Equal(7, add 7 0)", // 15
        "",
        "    [<Theory>]",
        "    [<InlineData(1, 1, 2)>]",
        "    member _.AddsPairs(a: int, b: int, expected: int) = Assert.Equal(expected, add a b)",
    };

    [Fact]
    public void GoToDefinition_UsesTheReportedLine_AndLandsOnTheMethod()
    {
        // From the attribute's line to the declaration below it, past a theory's data rows.
        Assert.Equal(8, MtpGoToDefinitionCommand.FindLine(FSharpTests, "adds two numbers", "Calculator.Tests", 7));
        Assert.Equal(15, MtpGoToDefinitionCommand.FindLine(FSharpTests, "AddsZero", "Calculator.Tests+CalculatorTests", 14));
        Assert.Equal(19, MtpGoToDefinitionCommand.FindLine(FSharpTests, "AddsPairs", "Calculator.Tests+CalculatorTests", 17));
        // A reported line the method is not at or below is still where the host says the test is.
        Assert.Equal(5, MtpGoToDefinitionCommand.FindLine(FSharpTests, "Missing", "Calculator.Tests", 5));
    }

    [Fact]
    public void GoToDefinition_WithoutALine_FindsTheMethodOfTheRightType()
    {
        // A nested type ("Module+Type", "Outer+Inner") is found by its own name, then the method from there on: not the
        // Helper's AddsZero above it.
        Assert.Equal(15, MtpGoToDefinitionCommand.FindLine(FSharpTests, "AddsZero", "Calculator.Tests+CalculatorTests"));
        Assert.Equal(8, MtpGoToDefinitionCommand.FindLine(FSharpTests, "adds two numbers", "Calculator.Tests"));
        // A whole identifier: "add" is not the "add" inside "adds two numbers" or "AddsZero".
        Assert.Equal(5, MtpGoToDefinitionCommand.FindLine(FSharpTests, "add", "Calculator.Tests"));
        // A file that does not mention the type is not the test's.
        Assert.Equal(0, MtpGoToDefinitionCommand.FindLine(FSharpTests, "AddsZero", "Other.Sample"));

        Assert.Equal("Inner", MtpGoToDefinitionCommand.ShortTypeName("Tests.Outer+Inner"));
        Assert.Equal("Fixture", MtpGoToDefinitionCommand.ShortTypeName("Tests.Fixture`1"));
        Assert.Equal("Sample", MtpGoToDefinitionCommand.ShortTypeName("Sample"));
        Assert.Null(MtpGoToDefinitionCommand.ShortTypeName(null!));
    }

    [Theory]
    [InlineData("true", "", "True", true)] // xunit 2 + Microsoft.NET.Test.Sdk, as the SDK's template makes it
    [InlineData("true", "true", "True", false)] // a Microsoft.Testing.Platform project
    [InlineData("true", "", "", false)] // not restored yet: the packages have not said anything
    [InlineData("", "", "True", false)] // no test project
    public void VsTestProject_IsARestoredTestProjectWithoutTheTestingPlatform(string isTest, string isPlatform, string restored, bool expected)
    {
        var properties = new Dictionary<string, string> {
            ["IsTestProject"] = isTest, ["IsTestingPlatformApplication"] = isPlatform, ["RestoreSuccess"] = restored
        };

        Assert.Equal(expected, MtpTestFramework.IsVsTestProject(name => properties[name]));
    }

    [Theory]
    [InlineData("   at Xunit.Assert.Equal() in /_/src/xunit.assert/Asserts/EqualityAsserts.cs:line 99\n   at Tests.Sample.Works() in {0}:line 27", 27)] // the framework's file is not here
    [InlineData("   at Tests.Sample.Works()", 12)] // without the symbols: the test itself
    [InlineData(null, 12)]
    public void AFailedTestHasTheLineOfTheUsersCode(string? stackTrace, int expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            var node = CreateNode("1", file: file, lineStart: 12, stackTrace: stackTrace?.Replace("{0}", file));
            var position = MtpTestResult.Create("Works", node, TestResultType.Failure).StackTraceFilePosition;
            Assert.Equal((file, expected), (position.FileName, position.BeginLine));
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>NUnit, xUnit and MSTest all report through this. The place must be a link of the Output window.</summary>
    [Theory]
    [InlineData("failed", "   at Tests.Sample.Check() in {0}:line 27\r\n   at Tests.Sample.Works() in {0}:line 14\r\n",
        "Works Failure|Expected 3|   at Tests.Sample.Check() in {0}:line 27|   at Tests.Sample.Works() in {0}:line 14")]
    [InlineData("failed", "at Tests.Sample.Works()", "Works Failure|Expected 3|   at Tests.Sample.Works()|   at Works in {0}:line 12")]
    [InlineData("failed", null, "Works Failure|Expected 3|   at Works in {0}:line 12")]
    [InlineData("skipped", null, "Works Ignored|Expected 3")]
    public void TheOutputOfAFailedTestHasItsStack(string state, string? stackTrace, string expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            var node = CreateNode("1", file: file, lineStart: 12, stackTrace: stackTrace?.Replace("{0}", file));
            var result = MtpTestResult.Create("Works", node, state == "failed" ? TestResultType.Failure : TestResultType.Ignored);
            result.Message = "Expected 3";
            var output = new StringWriter { NewLine = "|" };
            result.WriteTo(output, "Works");
            Assert.Equal(expected.Replace("{0}", file) + "|", output.ToString());
            if (state == "failed")
                Assert.Contains(output.ToString().Split('|'), line => ICSharpCode.SharpDevelop.Gui.OutputLinkPatterns.StackFrame.Match(line) is { Success: true } match
                    && match.Groups[1].Value == file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    static MtpTestNode CreateNode(string uid, string type = "Tests.Sample", string? file = null, string displayName = "Tests.Sample.Works",
        string method = "Works", int? lineStart = null, string? stackTrace = null)
    {
        var properties = new Dictionary<string, object?>
        {
            ["uid"] = uid,
            ["display-name"] = displayName,
            ["node-type"] = "action",
            ["location.type"] = type,
            ["location.file"] = file,
            ["location.method"] = method,
        };
        if (lineStart != null)
            properties["location.line-start"] = lineStart;
        if (stackTrace != null)
            properties["error.stacktrace"] = stackTrace;
        return MtpTestNode.FromJson(JsonSerializer.SerializeToElement(properties));
    }
}
