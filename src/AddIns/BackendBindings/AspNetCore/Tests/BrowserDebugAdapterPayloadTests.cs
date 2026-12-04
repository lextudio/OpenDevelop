using System.IO;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BrowserDebugAdapterPayloadTests
{
	[Fact]
	public void RejectsMissingScriptOrNode()
	{
		var root = Path.Combine(Path.GetTempPath(), "OpenDevelop-js-debug-missing-" + System.Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try {
			Assert.False(BrowserDebugAdapterPayload.TryCreate(root, Path.Combine(root, "missing-node"), out _));
		} finally { Directory.Delete(root, recursive: true); }
	}

	[Fact]
	public void LocatesStandaloneDapServerAndUsesStdio()
	{
		var root = Path.Combine(Path.GetTempPath(), "OpenDevelop-js-debug-" + System.Guid.NewGuid().ToString("N"));
		var script = Path.Combine(root, "out", "src");
		Directory.CreateDirectory(script);
		File.WriteAllText(Path.Combine(script, "dapDebugServer.js"), "// fixture");
		var node = Path.Combine(root, "node");
		File.WriteAllText(node, string.Empty);
		try {
			Assert.True(BrowserDebugAdapterPayload.TryCreate(root, node, out var start));
			Assert.Equal(Path.GetFullPath(node), start.FileName);
			Assert.Equal(Path.GetFullPath(root), start.WorkingDirectory);
			Assert.Equal(Path.Combine(root, "out", "src", "dapDebugServer.js"), start.ArgumentList[0]);
			Assert.True(start.RedirectStandardInput && start.RedirectStandardOutput && start.RedirectStandardError);
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}
}
