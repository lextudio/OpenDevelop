using System;
using System.IO;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class AddInMSBuildSdksTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-sdkresolvers-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void ResolverManifest_NamesTheResolverByItsFullPath()
    {
        string resolver = Path.Combine(root, "bin", "OpenDevelop.Addin.SdkResolver.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(resolver)!);
        File.WriteAllText(resolver, "");
        string folder = AddInMSBuildSdks.WriteResolverManifest(resolver, Path.Combine(root, "out"));
        string manifest = Path.Combine(folder, "OpenDevelop.Addin.SdkResolver", "OpenDevelop.Addin.SdkResolver.xml");
        Assert.Equal(resolver, XElement.Load(manifest).Element("Path")!.Value);
        // The same resolver gets the same folder; one elsewhere gets its own.
        Assert.Equal(folder, AddInMSBuildSdks.WriteResolverManifest(resolver, Path.Combine(root, "out")));
        string other = Path.Combine(root, "other", "OpenDevelop.Addin.SdkResolver.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "");
        Assert.NotEqual(folder, AddInMSBuildSdks.WriteResolverManifest(other, Path.Combine(root, "out")));
    }

    [Fact]
    public void ResolverManifest_NeedsTheResolver()
        => Assert.Null(AddInMSBuildSdks.WriteResolverManifest(Path.Combine(root, "missing.dll"), Path.Combine(root, "out")));

    [Fact]
    public void BindinglessLanguage_LoadsPlainMSBuildProjects()
    {
        var binding = new MSBuildProjectBinding("Python");
        Assert.Equal("Python", binding.Language);
        Assert.False(binding.HandlingMissingProject);
    }
}
