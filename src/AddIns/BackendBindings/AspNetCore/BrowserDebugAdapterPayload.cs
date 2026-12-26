using System;
using System.Diagnostics;
using System.IO;

namespace ICSharpCode.AspNetCore;

/// <summary>Locates and launches the standalone MIT vscode-js-debug DAP server.</summary>
public static class BrowserDebugAdapterPayload
{
	public static bool TryCreate(string payloadRoot, string nodeExecutable, out ProcessStartInfo startInfo)
	{
		startInfo = null;
		if (string.IsNullOrWhiteSpace(payloadRoot) || string.IsNullOrWhiteSpace(nodeExecutable))
			return false;
		var root = Path.GetFullPath(payloadRoot);
		var script = Path.Combine(root, "out", "src", "dapDebugServer.js");
		if (!File.Exists(script))
			script = Path.Combine(root, "src", "dapDebugServer.js");
		if (!File.Exists(script) || !File.Exists(nodeExecutable))
			return false;
		startInfo = new ProcessStartInfo {
			FileName = Path.GetFullPath(nodeExecutable),
			WorkingDirectory = root,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		startInfo.ArgumentList.Add(script);
		return true;
	}
}
