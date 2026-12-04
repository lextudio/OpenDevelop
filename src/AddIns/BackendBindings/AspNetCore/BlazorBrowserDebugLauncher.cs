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
		startInfo.ArgumentList.Add(applicationUrl);
		return true;
	}
}
