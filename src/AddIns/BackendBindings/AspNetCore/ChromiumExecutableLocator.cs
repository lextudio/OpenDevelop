using System;
using System.Collections.Generic;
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

	/// <summary>The browser CHROME_PATH names, else the first installed Chrome, Edge or Chromium; null when none is found.</summary>
	public static string FindInstalled() => Find(InstalledCandidates());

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
		} else {
			foreach (var name in new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge" })
				yield return "/usr/bin/" + name;
			yield return "/snap/bin/chromium";
		}
	}
}
