using System;
using System.Diagnostics;
using System.IO;

namespace ICSharpCode.AspNetCore;

/// <summary>Builds an isolated Chromium launch command for a Blazor debug session.</summary>
public static class BlazorBrowserDebugLauncher
{
	public static bool TryCreate(string browserExecutable, string applicationUrl, string profileDirectory, int remoteDebuggingPort, out ProcessStartInfo startInfo)
	{
		startInfo = null;
		if (string.IsNullOrWhiteSpace(browserExecutable) || !File.Exists(browserExecutable)
			|| string.IsNullOrWhiteSpace(applicationUrl) || string.IsNullOrWhiteSpace(profileDirectory)
			|| remoteDebuggingPort is < 1 or > 65535)
			return false;
		var profile = Path.GetFullPath(profileDirectory);
		Directory.CreateDirectory(profile);
		startInfo = new ProcessStartInfo {
			FileName = Path.GetFullPath(browserExecutable),
			WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(browserExecutable))!,
			UseShellExecute = false
		};
		startInfo.ArgumentList.Add("--remote-debugging-port=" + remoteDebuggingPort);
		startInfo.ArgumentList.Add("--user-data-dir=" + profile);
		startInfo.ArgumentList.Add("--no-first-run");
		startInfo.ArgumentList.Add("--no-default-browser-check");
		// Edge signs a new profile in with the work account of Windows and starts to sync passwords and history into it. A guest
		// window has no account. Chrome does not do that by itself and keeps its normal window.
		startInfo.ArgumentList.Add("--disable-sync");
		if (IsEdge(browserExecutable))
			startInfo.ArgumentList.Add("--guest");
		startInfo.ArgumentList.Add(applicationUrl);
		return true;
	}

	static bool IsEdge(string browserExecutable) =>
		Path.GetFileNameWithoutExtension(browserExecutable) is { } name
		&& (name.Contains("msedge", StringComparison.OrdinalIgnoreCase) || name.Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase)
			|| name.Contains("microsoft-edge", StringComparison.OrdinalIgnoreCase));
}
