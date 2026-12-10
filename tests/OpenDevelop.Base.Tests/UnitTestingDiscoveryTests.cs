using System.Text.Json;
using ICSharpCode.UnitTesting;
using ICSharpCode.UnitTesting.Mtp;
using ICSharpCode.UnitTesting.Simple;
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

    static MtpTestNode CreateNode(string uid, string type = "Tests.Sample", string? file = null)
    {
        var json = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["uid"] = uid,
            ["display-name"] = "Tests.Sample.Works",
            ["node-type"] = "action",
            ["location.type"] = type,
            ["location.file"] = file,
            ["location.method"] = "Works",
        });
        return MtpTestNode.FromJson(json);
    }
}
