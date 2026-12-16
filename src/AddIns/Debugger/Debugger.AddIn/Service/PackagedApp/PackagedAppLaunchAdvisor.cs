using System;
using System.IO;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.PackagedApp
{
	/// <summary>
	/// Explains why a packaged (MSIX) project cannot simply be started as a plain process.
	///
	/// A WinUI project that has a Package.appxmanifest and does not set WindowsPackageType=None is a
	/// packaged app: it expects package identity. Started the way <see cref="DotNetStartBehavior"/>
	/// starts every project (the apphost or managed dll, no identity) it dies before or inside Main,
	/// first with REGDB_E_CLASSNOTREG from the Windows App SDK auto-initializer and then, once that is
	/// out of the way, with 0x80073D57 "The process has no application identity". Neither message says
	/// what to do. Giving such an app identity means registering a loose-layout development package,
	/// which Windows only allows when Developer Mode is on, so that is the first thing to tell the user.
	/// The other way out, WindowsPackageType=None, is the project's own decision and only works when the
	/// app does not itself need identity, so the message names it without applying it.
	/// </summary>
	public static class PackagedAppLaunchAdvisor
	{
		const string AppModelUnlockKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock";

		/// <summary>
		/// The text to show instead of starting <paramref name="project"/>, or null when nothing is
		/// known to stand in the way. Only Windows with Developer Mode off is reported.
		/// </summary>
		public static string GetBlockingMessage(MSBuildBasedProject project)
		{
			if (project == null || !OperatingSystem.IsWindows())
				return null;
			return GetBlockingMessage(
				project.Name,
				HasPackageManifest(project.Directory),
				project.GetEvaluatedProperty("WindowsPackageType"),
				IsTrue(project.GetEvaluatedProperty("UseWinUI")) || IsTrue(project.GetEvaluatedProperty("EnableMsixTooling")),
				IsDeveloperModeEnabled());
		}

		/// <summary>True for a packaged WinUI / MSIX project (see <see cref="IsPackagedProject(bool, string, bool)"/>).</summary>
		public static bool IsPackagedProject(MSBuildBasedProject project)
		{
			if (project == null || !OperatingSystem.IsWindows())
				return false;
			return IsPackagedProject(
				HasPackageManifest(project.Directory),
				project.GetEvaluatedProperty("WindowsPackageType"),
				IsTrue(project.GetEvaluatedProperty("UseWinUI")) || IsTrue(project.GetEvaluatedProperty("EnableMsixTooling")));
		}

		/// <summary>
		/// What stands in the way of the winapp CLI, or null when it is usable. <paramref name="cliPath"/> is
		/// null when it was not found; <paramref name="cliVersion"/> is null when it was found but printed no version.
		/// </summary>
		public static string GetCliMessage(string projectName, string cliPath, Version cliVersion)
		{
			string unpackaged = "Or run it unpackaged: set WindowsPackageType to None in the project and use the Project launch profile "
				+ "(only for an app that does not itself depend on package identity).";
			if (cliPath == null)
				return "'" + projectName + "' is a packaged (MSIX) app. The IDE starts it with package identity through the "
					+ "Windows App Development CLI (winapp), which is not installed or not on PATH.\n"
					+ "\n"
					+ "  Install it with:  " + WinAppCli.InstallCommand + "\n"
					+ "  then start the project again. " + unpackaged;
			if (cliVersion != null && cliVersion < WinAppCli.MinimumVersion)
				return "The Windows App Development CLI (winapp) at " + cliPath + " is version " + cliVersion
					+ "; the IDE needs " + WinAppCli.MinimumVersion + " or newer to start '" + projectName + "' (a packaged MSIX app).\n"
					+ "\n"
					+ "  Update it with:  winget upgrade --id Microsoft.WinAppCli\n"
					+ "  then start the project again. " + unpackaged;
			return null;
		}

		/// <summary>The decision itself, without a project or a registry, so it can be tested.</summary>
		public static string GetBlockingMessage(string projectName, bool hasPackageManifest, string windowsPackageType,
			bool usesWinUiOrMsixTooling, bool developerModeEnabled)
		{
			if (!IsPackagedProject(hasPackageManifest, windowsPackageType, usesWinUiOrMsixTooling))
				return null;
			if (developerModeEnabled)
				return null;
			return "'" + projectName + "' is a packaged (MSIX) app. It needs package identity, and Developer Mode is "
				+ "not enabled on this machine, so Windows will not let the IDE register the development package it runs as.\n"
				+ "\n"
				+ "  1. Turn on Developer Mode (Settings > System > For developers), then start the project again.\n"
				+ "  2. Or run it unpackaged: set WindowsPackageType to None in the project and use the Project launch profile. "
				+ "This only works when the app does not itself depend on package identity; an app that does stops with "
				+ "'The process has no application identity' (0x80073D57), or 'Class not registered' (0x80040154) "
				+ "from the Windows App SDK initializer.";
		}

		/// <summary>A manifest, no explicit unpackaged setting, and a WinUI / MSIX-tooling project.</summary>
		public static bool IsPackagedProject(bool hasPackageManifest, string windowsPackageType, bool usesWinUiOrMsixTooling)
		{
			if (!hasPackageManifest || !usesWinUiOrMsixTooling)
				return false;
			return !string.Equals(windowsPackageType?.Trim(), "None", StringComparison.OrdinalIgnoreCase);
		}

		static bool HasPackageManifest(string projectDirectory)
		{
			if (string.IsNullOrEmpty(projectDirectory))
				return false;
			return File.Exists(Path.Combine(projectDirectory, "Package.appxmanifest"))
				|| File.Exists(Path.Combine(projectDirectory, "appxmanifest.xml"));
		}

		static bool IsTrue(string value)
		{
			return string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Developer Mode is AppModelUnlock\AllowDevelopmentWithoutDevLicense = 1. Unreadable counts as
		/// enabled: the message must not block a machine whose state could not be determined.
		/// </summary>
		public static bool IsDeveloperModeEnabled()
		{
			if (!OperatingSystem.IsWindows())
				return true;
			try {
				using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(AppModelUnlockKey)) {
					return key?.GetValue("AllowDevelopmentWithoutDevLicense") is int value && value == 1;
				}
			} catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) {
				return true;
			}
		}
	}
}
