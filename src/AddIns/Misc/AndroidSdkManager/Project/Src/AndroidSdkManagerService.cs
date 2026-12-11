// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;

using ICSharpCode.Core;

namespace ICSharpCode.AndroidSdkManager
{
	/// <summary>
	/// Wraps the Android command-line `sdkmanager` tool: locating it under an SDK root,
	/// listing installed/available packages, and installing/uninstalling by package id.
	/// </summary>
	public sealed class AndroidSdkManagerService
	{
		const string SdkPathPropertyKey = "AndroidSdkManager.SdkPath";

		public static string GetSavedSdkPath()
		{
			var saved = SD.PropertyService.Get(SdkPathPropertyKey, string.Empty);
			if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
				return saved;
			// Fall back to auto-discovery when nothing usable was saved (including an empty value left by a
			// previous run that never configured the SDK).
			var discovered = FindDefaultSdkPath();
			if (!string.IsNullOrEmpty(discovered))
				SaveSdkPath(discovered);
			return discovered ?? string.Empty;
		}

		public static void SaveSdkPath(string path)
		{
			SD.PropertyService.Set(SdkPathPropertyKey, path ?? string.Empty);
		}

		static string FindDefaultSdkPath()
		{
			var androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
			if (!string.IsNullOrEmpty(androidHome) && Directory.Exists(androidHome))
				return androidHome;

			var androidSdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
			if (!string.IsNullOrEmpty(androidSdkRoot) && Directory.Exists(androidSdkRoot))
				return androidSdkRoot;

			var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
			var defaultWindowsPath = Path.Combine(localAppData, "Android", "Sdk");
			if (Directory.Exists(defaultWindowsPath))
				return defaultWindowsPath;

			// macOS/Linux conventional locations
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			foreach (var candidate in new[] {
				Path.Combine(home, "Library", "Android", "sdk"),
				Path.Combine(home, "Android", "Sdk"),
			}) {
				if (Directory.Exists(candidate))
					return candidate;
			}

			return null;
		}

		/// <summary>
		/// Finds sdkmanager under &lt;sdkRoot&gt;/cmdline-tools/&lt;version&gt;/bin, preferring "latest",
		/// falling back to the legacy &lt;sdkRoot&gt;/tools/bin location.
		/// </summary>
		public static string FindSdkManagerExecutable(string sdkRoot)
		{
			if (string.IsNullOrEmpty(sdkRoot) || !Directory.Exists(sdkRoot))
				return null;

			var exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "sdkmanager.bat" : "sdkmanager";

			var cmdlineToolsDir = Path.Combine(sdkRoot, "cmdline-tools");
			if (Directory.Exists(cmdlineToolsDir)) {
				var latest = Path.Combine(cmdlineToolsDir, "latest", "bin", exeName);
				if (File.Exists(latest))
					return latest;

				var candidate = Directory.EnumerateDirectories(cmdlineToolsDir)
					.OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
					.Select(d => Path.Combine(d, "bin", exeName))
					.FirstOrDefault(File.Exists);
				if (candidate != null)
					return candidate;
			}

			var legacy = Path.Combine(sdkRoot, "tools", "bin", exeName);
			return File.Exists(legacy) ? legacy : null;
		}

		public async Task<IReadOnlyList<SdkPackage>> ListPackagesAsync(string sdkRoot)
		{
			// Plain --list prints the pipe-delimited tables the parser understands. --verbose switches current
			// cmdline-tools to a block-per-package format ("build-tools;34.0.0" then indented "Version:" lines),
			// which the parser would drop entirely, leaving the Platforms/Tools trees empty.
			var (output, _) = await RunAsync(sdkRoot, "--list", stdin: null).ConfigureAwait(false);
			return SdkManagerOutputParser.Parse(output);
		}

		public async Task<bool> InstallAsync(string sdkRoot, IEnumerable<string> packageIds)
		{
			var args = "--install " + string.Join(" ", packageIds.Select(Quote));
			// sdkmanager prompts "Accept? (y/N)" for licenses on stdin; auto-accept.
			var (_, exitCode) = await RunAsync(sdkRoot, args, stdin: RepeatYes()).ConfigureAwait(false);
			return exitCode == 0;
		}

		public async Task<bool> UninstallAsync(string sdkRoot, IEnumerable<string> packageIds)
		{
			var args = "--uninstall " + string.Join(" ", packageIds.Select(Quote));
			var (_, exitCode) = await RunAsync(sdkRoot, args, stdin: null).ConfigureAwait(false);
			return exitCode == 0;
		}

		static string Quote(string id)
		{
			return "\"" + id + "\"";
		}

		static string RepeatYes()
		{
			return string.Concat(Enumerable.Repeat("y\n", 50));
		}

		static async Task<(string Output, int ExitCode)> RunAsync(string sdkRoot, string arguments, string stdin)
		{
			var executable = FindSdkManagerExecutable(sdkRoot);
			if (executable == null)
				throw new InvalidOperationException(string.Format(ResourceService.GetString("AndroidSdkManager.CouldNotFindSdkManager"), sdkRoot));

			var startInfo = new ProcessStartInfo {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = stdin != null,
				CreateNoWindow = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8,
			};
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
			    executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) {
				// CreateProcess cannot start a batch file directly; sdkmanager is a .bat on Windows.
				startInfo.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
				startInfo.Arguments = "/d /s /c \"\"" + executable + "\" " + arguments + "\"";
			} else {
				startInfo.FileName = executable;
				startInfo.Arguments = arguments;
			}
			startInfo.EnvironmentVariables["ANDROID_HOME"] = sdkRoot;

			using (var process = new Process { StartInfo = startInfo }) {
				var output = new StringBuilder();
				process.OutputDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };
				process.ErrorDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };

				process.Start();
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();

				if (stdin != null) {
					try {
						await process.StandardInput.WriteAsync(stdin).ConfigureAwait(false);
						process.StandardInput.Close();
					} catch (IOException) {
						// sdkmanager stopped reading before it had all the answers (it ended, after an error for example):
						// its exit code tells how it went. Close again so that disposing the process does not raise this.
						try {
							process.StandardInput.Close();
						} catch (IOException) {
						}
					}
				}

				await process.WaitForExitAsync().ConfigureAwait(false);
				return (output.ToString(), process.ExitCode);
			}
		}
	}
}
