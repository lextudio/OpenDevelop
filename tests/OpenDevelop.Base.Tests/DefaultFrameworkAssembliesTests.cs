using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Files without resolved references still need a framework, also where the running .NET is not a folder of files (Android).</summary>
public class DefaultFrameworkAssembliesTests
{
    [Fact]
    public void TheRunningFrameworkIsUsedWhenItIsAFolder()
    {
        string core = typeof(object).Assembly.Location;

        Assert.Contains(core, DefaultFrameworkAssemblies.Find(core, null));
    }

    [Fact]
    public void WithoutAFileTheNewestReferenceAssembliesOfTheSdkAreUsed()
    {
        string root = Directory.CreateTempSubdirectory("od-framework").FullName;
        try
        {
            foreach (string version in new[] { "9.0.4", "11.0.1", "10.0.0-rc.1" })
            {
                string folder = Path.Combine(root, "packs", "Microsoft.NETCore.App.Ref", version, "ref", "net" + version.Split('.')[0] + ".0");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "System.Runtime.dll"), "");
            }

            string file = Assert.Single(DefaultFrameworkAssemblies.Find("", root));

            Assert.Contains("11.0.1", file, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void WithoutAnSdkThereIsNothing()
    {
        Assert.Empty(DefaultFrameworkAssemblies.Find("", null));
        Assert.Empty(DefaultFrameworkAssemblies.Find("", Path.Combine(Path.GetTempPath(), "no-such-sdk")));
    }
}
