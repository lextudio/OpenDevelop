using System;
using System.IO;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FolderMarkerTests
{
    [Fact]
    public void FindsOnlyRootFilesWithPlainNames()
    {
        var root = Path.Combine(Path.GetTempPath(), "marker-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        try {
            string[] names = ["pyproject.toml", "../outside.toml", "nested/inner.toml", "", ".."];
            Assert.Null(FolderWorkspace.FindMarker(root, names));
            File.WriteAllText(Path.Combine(root, "nested", "inner.toml"), "");
            File.WriteAllText(Path.Combine(root, "nested", "pyproject.toml"), "");
            Assert.Null(FolderWorkspace.FindMarker(root, names));
            File.WriteAllText(Path.Combine(root, "pyproject.toml"), "");
            Assert.Equal(Path.Combine(root, "pyproject.toml"), FolderWorkspace.FindMarker(root, names));
            Assert.Null(FolderWorkspace.FindMarker(root, null));
        } finally {
            Directory.Delete(root, recursive: true);
        }
    }
}
