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

    [Fact]
    public void FindsAnExtensionAtTheRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "marker-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        try {
            string[] names = ["*.lpi", "pyproject.toml"];
            File.WriteAllText(Path.Combine(root, "nested", "inner.lpi"), "");
            File.WriteAllText(Path.Combine(root, "app.lpi.bak"), "");
            Assert.Null(FolderWorkspace.FindMarker(root, names));
            Assert.Null(FolderWorkspace.FindMarker(Path.Combine(root, "missing"), names));
            File.WriteAllText(Path.Combine(root, "b.lpi"), "");
            File.WriteAllText(Path.Combine(root, "a.LPI"), "");
            Assert.Equal(Path.Combine(root, "a.LPI"), FolderWorkspace.FindMarker(root, names));
        } finally {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class FolderOpenTests
{
    [Fact]
    public void AnyFolderOpensExceptADriveRootOrTheHomeFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "plain-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            Assert.True(FolderWorkspace.CanOpen(root));
            Assert.True(FolderWorkspace.CanOpen(root + Path.DirectorySeparatorChar));
            Assert.False(FolderWorkspace.CanOpen(Path.Combine(root, "missing")));
            Assert.False(FolderWorkspace.CanOpen(""));
            Assert.False(FolderWorkspace.CanOpen(Path.GetPathRoot(root)));
            Assert.False(FolderWorkspace.CanOpen(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        } finally {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TrustAnchorIsTheTrustFileElseThePlainFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "plain-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string anchor = FolderWorkspace.TrustAnchor(root);
            // WorkspaceTrust takes the directory of the path it is given: for a plain folder, that is the folder itself.
            Assert.Equal(Path.GetFullPath(root), Path.GetDirectoryName(anchor));
            File.WriteAllText(Path.Combine(root, "package.json"), "{}");
            Assert.Equal(Path.Combine(root, "package.json"), FolderWorkspace.TrustAnchor(root));
        } finally {
            Directory.Delete(root, recursive: true);
        }
    }
}
