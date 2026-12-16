using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace ICSharpCode.AspNetCore;

/// <summary>Locates an already-installed Chromium-family browser without downloading one.</summary>
public static class ChromiumExecutableLocator
{
	public static string Find(IEnumerable<string> candidates)
	{
		if (candidates is null)
			throw new ArgumentNullException(nameof(candidates));
		foreach (var candidate in candidates) {
			if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
				return Path.GetFullPath(candidate);
		}
		return null;
	}

	/// <summary>
	/// The browser the CHROME_PATH environment variable names, else the first installed Chrome, Edge, Chromium or (macOS) Arc.
	/// Null when none is found.
	/// </summary>
	public static string FindInstalled() => Find(InstalledCandidates());

	/// <summary>
	/// Why this browser cannot be started for debugging now, or null when it can. Arc allows one instance only: a second one shows
	/// an alert and never opens its DevTools port, whatever profile it is given.
	/// </summary>
	public static string WhyItCannotStart(string browserExecutable, Func<string, bool> isRunning = null)
	{
		const string arc = "/Arc.app/Contents/MacOS/Arc";
		if (browserExecutable?.EndsWith(arc, StringComparison.Ordinal) != true || !(isRunning ?? IsRunning)("Arc"))
			return null;
		return "Arc is already open, and it allows only one instance, so a page cannot be debugged in it. Quit Arc, or install Chrome, Edge or Chromium (or name one in the CHROME_PATH environment variable).";
	}

	static bool IsRunning(string processName)
	{
		var processes = Process.GetProcessesByName(processName);
		foreach (var process in processes)
			process.Dispose();
		return processes.Length > 0;
	}

	static IEnumerable<string> InstalledCandidates()
	{
		yield return Environment.GetEnvironmentVariable("CHROME_PATH");
		if (OperatingSystem.IsWindows()) {
			foreach (var root in new[] {
				Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
				Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
				Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) }) {
				if (string.IsNullOrEmpty(root))
					continue;
				yield return Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
				yield return Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
			}
		} else if (OperatingSystem.IsMacOS()) {
			yield return "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
			yield return "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge";
			yield return "/Applications/Chromium.app/Contents/MacOS/Chromium";
			yield return "/Applications/Arc.app/Contents/MacOS/Arc";
		} else {
			foreach (var name in new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge" })
				yield return "/usr/bin/" + name;
			yield return "/snap/bin/chromium";
		}
	}
}
