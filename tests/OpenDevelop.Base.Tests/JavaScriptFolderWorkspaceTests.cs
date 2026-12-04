using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class JavaScriptFolderWorkspaceTests
{
    [Fact]
    public void DetectsRootManifestsAndChecksPathBoundaries()
    {
        var root = Path.Combine(Path.GetTempPath(), "js-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        try {
            Assert.Null(JavaScriptFolderWorkspace.FindManifest(root));
            File.WriteAllText(Path.Combine(root, "nested", "package.json"), "{}");
            Assert.Null(JavaScriptFolderWorkspace.FindManifest(root));
            File.WriteAllText(Path.Combine(root, "tsconfig.json"), "{}");
            Assert.Equal(Path.Combine(root, "tsconfig.json"), JavaScriptFolderWorkspace.FindManifest(root));
            File.WriteAllText(Path.Combine(root, "package.json"), "{}");
            Assert.Equal(Path.Combine(root, "package.json"), JavaScriptFolderWorkspace.FindManifest(root));
            Assert.True(JavaScriptFolderWorkspace.ContainsFile(root, Path.Combine(root, "nested", "index.ts")));
            Assert.False(JavaScriptFolderWorkspace.ContainsFile(root, root + "-other/index.ts"));
            Assert.False(JavaScriptFolderWorkspace.ContainsFile(root, Path.Combine(root, "..", "outside.ts")));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SymlinkInsideWorkspaceRemainsAWorkspaceDocument()
    {
        if (OperatingSystem.IsWindows()) return;
        var parent = Path.Combine(Path.GetTempPath(), "js-link-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "workspace");
        Directory.CreateDirectory(root);
        try {
            string outside = Path.Combine(parent, "outside.ts");
            File.WriteAllText(outside, "");
            string link = Path.Combine(root, "link.ts");
            File.CreateSymbolicLink(link, outside);
            Assert.True(JavaScriptFolderWorkspace.ContainsFile(root, link));
            Assert.False(JavaScriptFolderWorkspace.ContainsFile(root, outside));
        } finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void ExistingCaseAliasesFollowTheFilesystem()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var parent = Path.Combine(Path.GetTempPath(), "case-test-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "Project");
        var alias = Path.Combine(parent, "project");
        Directory.CreateDirectory(root);
        try {
            File.WriteAllText(Path.Combine(root, "file.ts"), "");
            bool sameDirectory = Directory.Exists(alias);
            Assert.Equal(sameDirectory, JavaScriptFolderWorkspace.ContainsFile(root, Path.Combine(alias, "file.ts")));
            if (!sameDirectory) {
                Directory.CreateDirectory(alias);
                File.WriteAllText(Path.Combine(alias, "file.ts"), "");
                Assert.False(JavaScriptFolderWorkspace.ContainsFile(root, Path.Combine(alias, "file.ts")));
            }
        } finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void SupersededFolderScanStopsBeforeEnumeratingTheWholeTree()
    {
        var root = Path.Combine(Path.GetTempPath(), "scan-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(root, i + ".ts"), "");
            var assembly = System.Reflection.Assembly.Load("OpenDevelop");
            var builder = assembly.GetType("ICSharpCode.SharpDevelop.Services.ProjectBrowserTreeBuilder", throwOnError: true)!;
            var method = builder.GetMethod("BuildFolderTree", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            int checks = 0;
            Func<bool> cancelled = () => ++checks == 5;
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => method.Invoke(null, new object[] { root, cancelled }));
            Assert.IsType<OperationCanceledException>(error.InnerException);
            Assert.Equal(5, checks);
        } finally { Directory.Delete(root, true); }
    }
}
