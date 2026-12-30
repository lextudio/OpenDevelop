// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project.Sdk
{
	/// <summary>Visual Studio, or its Build Tools, with the MSBuild.exe it has.</summary>
	public sealed class VisualStudioInstallation
	{
		public string Name { get; init; }
		public string RootPath { get; init; }
		public bool IsPrerelease { get; init; }
		public string MSBuild { get; init; }
		public Version MSBuildVersion { get; init; }

		/// <summary>Whether it has a C++ compiler.</summary>
		public bool HasCpp { get; init; }

		/// <summary>Whether it can build F# projects, which is a component of its own in the Build Tools.</summary>
		public bool HasFSharp { get; init; }
	}

	/// <summary>
	/// On Windows the user chooses in Tools > Options > .NET SDK whether the .NET CLI or the MSBuild of Visual Studio builds the .NET
	/// projects, and which Visual Studio that is. The C++ add-in reads the second setting too. The settings are read for each build.
	/// </summary>
	public static class VisualStudioBuildTools
	{
		const string BuildsDotNetProjectsKey = "VisualStudioBuildTools.BuildsDotNetProjects";
		/// <summary>Also read by CppBuildTools of the C++ add-in, which works with IDEs that do not have this class.</summary>
		const string SelectedRootPathKey = "VisualStudioBuildTools.Installation";

		/// <summary>Whether .NET projects are built with the MSBuild of Visual Studio.</summary>
		public static bool BuildsDotNetProjects {
			get { return OperatingSystem.IsWindows() && SD.PropertyService.Get(BuildsDotNetProjectsKey, false); }
			set { SD.PropertyService.Set(BuildsDotNetProjectsKey, value); }
		}

		/// <summary>The folder of the Visual Studio to use; empty for the newest one.</summary>
		public static string SelectedRootPath {
			get { return SD.PropertyService.Get(SelectedRootPathKey, string.Empty); }
			set { SD.PropertyService.Set(SelectedRootPathKey, value ?? string.Empty); }
		}

		/// <summary>Raised on the main thread after the user has chosen other tools or another .NET SDK.</summary>
		public static event EventHandler Changed;

		internal static void OnChanged() => Changed?.Invoke(null, EventArgs.Empty);

		/// <summary>Part of the key of everything that depends on the tools: empty for the .NET CLI.</summary>
		internal static string CacheKey {
			get {
				if (!BuildsDotNetProjects)
					return string.Empty;
				try {
					var tools = Require();
					return "|" + tools.MSBuild + "|" + tools.MSBuildVersion;
				} catch (InvalidOperationException) {
					return "|none";
				}
			}
		}

		static readonly object findLock = new object();
		static (long At, IReadOnlyList<VisualStudioInstallation> Installations) lastFound;

		/// <summary>The installations that have MSBuild: releases before previews, newest first.</summary>
		/// <param name="refresh">False: an answer of the last seconds will do.</param>
		public static IReadOnlyList<VisualStudioInstallation> Find(bool refresh = false)
		{
			if (!OperatingSystem.IsWindows())
				return Array.Empty<VisualStudioInstallation>();
			lock (findLock) {
				if (refresh || lastFound.Installations == null || Environment.TickCount64 - lastFound.At > 10_000)
					lastFound = (Environment.TickCount64, Parse(RunVsWhere()));
				return lastFound.Installations;
			}
		}

		static string RunVsWhere()
		{
			string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
			string vswhere = Path.Combine(programFiles, "Microsoft Visual Studio", "Installer", "vswhere.exe");
			if (!File.Exists(vswhere))
				return null;
			var start = new ProcessStartInfo(vswhere) {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				CreateNoWindow = true,
				StandardOutputEncoding = System.Text.Encoding.UTF8,
			};
			foreach (string argument in new[] { "-all", "-prerelease", "-sort", "-products", "*", "-format", "json", "-utf8" })
				start.ArgumentList.Add(argument);
			try {
				using var process = Process.Start(start);
				var output = process.StandardOutput.ReadToEndAsync();
				if (process.WaitForExit(10_000) && output.Wait(10_000))
					return output.Result;
				process.Kill();
			} catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or AggregateException) {
				LoggingService.Warn("vswhere failed", ex);
			}
			return null;
		}

		/// <summary>Reads the JSON of vswhere, which lists the newest first.</summary>
		internal static IReadOnlyList<VisualStudioInstallation> Parse(string json)
		{
			var found = new List<VisualStudioInstallation>();
			if (string.IsNullOrWhiteSpace(json))
				return found;
			try {
				using var document = JsonDocument.Parse(json);
				foreach (var entry in document.RootElement.EnumerateArray()) {
					string Text(string name) => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
					bool isPrerelease = entry.TryGetProperty("isPrerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True;
					if (Describe(Text("installationPath"), Text("displayName"), isPrerelease) is { } installation)
						found.Add(installation);
				}
			} catch (Exception ex) when (ex is JsonException or InvalidOperationException) {
				LoggingService.Warn("The answer of vswhere cannot be read", ex);
			}
			return found.OrderBy(installation => installation.IsPrerelease).ToList();
		}

		/// <summary>The installation in a folder; null when it has no MSBuild.exe.</summary>
		public static VisualStudioInstallation Describe(string rootPath, string name = null, bool isPrerelease = false)
		{
			if (string.IsNullOrWhiteSpace(rootPath))
				return null;
			rootPath = rootPath.TrimEnd('\\', '/');
			string bin = Path.Combine(rootPath, "MSBuild", "Current", "Bin");
			string native = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
			string msbuild = new[] { Path.Combine(bin, native, "MSBuild.exe"), Path.Combine(bin, "MSBuild.exe") }.FirstOrDefault(File.Exists);
			if (msbuild == null)
				return null;
			var version = FileVersionInfo.GetVersionInfo(msbuild);
			return new VisualStudioInstallation {
				Name = name ?? Path.GetFileName(rootPath),
				RootPath = rootPath,
				IsPrerelease = isPrerelease,
				MSBuild = msbuild,
				MSBuildVersion = new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart),
				HasCpp = Directory.Exists(Path.Combine(rootPath, "VC", "Tools", "MSVC")),
				// The two places where Microsoft.NET.Sdk.FSharpTargetsShim.targets looks; MSBuild.exe does not use the F# compiler of the .NET SDK.
				HasFSharp = new[] { Path.Combine(Path.GetDirectoryName(msbuild), "FSharp"), Path.Combine(rootPath, "MSBuild", "Microsoft", "VisualStudio", "v" + version.FileMajorPart + ".0", "FSharp") }
					.Any(folder => File.Exists(Path.Combine(folder, "Microsoft.FSharp.NetSdk.targets"))),
			};
		}

		/// <summary>The installation to use. One that the user selected and that is gone is not replaced by another.</summary>
		/// <exception cref="InvalidOperationException">There is none; the message says what to do.</exception>
		public static VisualStudioInstallation Require()
		{
			return Choose(Find(), SelectedRootPath);
		}

		internal static VisualStudioInstallation Choose(IReadOnlyList<VisualStudioInstallation> found, string selected)
		{
			if (string.IsNullOrEmpty(selected))
				return found.FirstOrDefault() ?? throw new InvalidOperationException(DotNetSdkService.Localized("Build.VisualStudio.NotFound",
					"No Visual Studio or Build Tools with MSBuild were found. Install them, select their folder, or select the .NET CLI in Tools > Options > .NET SDK."));
			return found.FirstOrDefault(installation => DotNetSdkService.SameRoot(installation.RootPath, selected)) ?? Describe(selected)
				?? throw new InvalidOperationException(DotNetSdkService.Localized("Build.VisualStudio.NoMSBuild",
					"'{0}' has no MSBuild.exe. Select another Visual Studio in Tools > Options > .NET SDK.", selected));
		}

		/// <summary>
		/// The program for a <c>dotnet</c> command that is one of MSBuild's, and its arguments: <c>dotnet</c> itself, or the MSBuild.exe
		/// the user chose, for which <paramref name="environment"/> gets the .NET SDK to use. The caller has removed what the IDE set for its own MSBuild.
		/// </summary>
		/// <exception cref="InvalidOperationException">The chosen MSBuild cannot be used.</exception>
		public static (string Executable, IReadOnlyList<string> Arguments) GetProgram(DotNetSdkService.SdkChoice choice, IReadOnlyList<string> dotnetArguments, IDictionary<string, string> environment)
		{
			if (!BuildsDotNetProjects)
				return (choice.Sdk.DotnetExecutablePath, dotnetArguments);
			var tools = Require();
			CheckLanguages(tools, dotnetArguments);
			string version = SdkVersionFor(tools, choice, HighestTargetFrameworkMajor);
			foreach (var variable in EnvironmentFor(choice, version))
				environment[variable.Key] = variable.Value;
			// These are the .NET CLI's own; MSBuild.exe finds its SDKs through its resolvers.
			environment.Remove("MSBuildSDKsPath");
			if (AddInMSBuildSdks.ChildResolversFolder is { } resolvers)
				environment["MSBUILDADDITIONALSDKRESOLVERSFOLDER_NETFRAMEWORK"] = resolvers;
			// With a language MSBuild.exe writes UTF-8, which is how its output is read; without one, the console's code page.
			if (!environment.TryGetValue("DOTNET_CLI_UI_LANGUAGE", out string language) || string.IsNullOrEmpty(language))
				environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
			return (tools.MSBuild, ToMSBuildArguments(dotnetArguments));
		}

		/// <summary>Whether the tools cannot build one of these projects. Each is then built on its own, and that one says why it fails.</summary>
		internal static bool LacksLanguageOf(IEnumerable<string> projectFiles)
		{
			return BuildsDotNetProjects && !Require().HasFSharp && projectFiles.Any(IsFSharpProject);
		}

		static bool IsFSharpProject(string file) => file.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase);

		/// <summary>Without the F# component MSBuild.exe only says that the project has no target "Build".</summary>
		internal static void CheckLanguages(VisualStudioInstallation tools, IReadOnlyList<string> arguments)
		{
			if (!tools.HasFSharp && arguments.Any(IsFSharpProject))
				throw new InvalidOperationException(DotNetSdkService.Localized("Build.VisualStudio.NoFSharp",
					"{0} cannot build F# projects. Add its F# compiler in the Visual Studio Installer, or select the .NET CLI in Tools > Options > .NET SDK.", tools.Name));
		}

		internal static IReadOnlyDictionary<string, string> EnvironmentFor(DotNetSdkService.SdkChoice choice, string version)
		{
			var result = new Dictionary<string, string> {
				["DOTNET_ROOT"] = choice.Sdk.RootPath,
				["DOTNET_HOST_PATH"] = choice.Sdk.DotnetExecutablePath,
				["DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR"] = choice.Sdk.RootPath,
			};
			// The resolver takes the SDK of the project's global.json, or the newest; any other one has to be named.
			if (choice.IsPreview || version != choice.Version) {
				result["DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR"] = Path.Combine(choice.Sdk.RootPath, "sdk", version, "Sdks");
				result["DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER"] = version;
			}
			return result;
		}

		/// <summary>
		/// The version of the .NET SDK for this MSBuild: the chosen one, or when that needs a newer MSBuild, the newest in the same folder
		/// that this one can use and that is new enough for the projects.
		/// </summary>
		internal static string SdkVersionFor(VisualStudioInstallation tools, DotNetSdkService.SdkChoice choice, Func<int> requiredMajor)
		{
			Version Needed(string version)
			{
				string file = Path.Combine(choice.Sdk.RootPath, "sdk", version, "minimumMSBuildVersion");
				return File.Exists(file) && Version.TryParse(File.ReadAllText(file).Trim(), out var needed) ? needed : new Version(0, 0);
			}
			var needed = Needed(choice.Version);
			if (needed <= tools.MSBuildVersion)
				return choice.Version;
			if (!choice.PinnedByGlobalJson) {
				int major = requiredMajor();
				// InstalledSdkVersions is in ascending order.
				string older = choice.Sdk.InstalledSdkVersions.LastOrDefault(version => DotNetSdkService.SdkMajorVersion(version) >= major && Needed(version) <= tools.MSBuildVersion);
				if (older != null)
					return older;
			}
			throw new InvalidOperationException(DotNetSdkService.Localized("Build.VisualStudio.TooOld",
				"{0} has MSBuild {1}, but .NET SDK {2} needs at least {3}. Update Visual Studio, or select the .NET CLI in Tools > Options > .NET SDK.",
				tools.Name, tools.MSBuildVersion, choice.Version, needed));
		}

		static int HighestTargetFrameworkMajor()
		{
			var frameworks = (SD.ProjectService.CurrentSolution?.Projects ?? Enumerable.Empty<IProject>()).OfType<MSBuildBasedProject>()
				.SelectMany(project => ((project.GetEvaluatedProperty("TargetFramework") ?? "") + ";" + project.GetEvaluatedProperty("TargetFrameworks")).Split(';'));
			return frameworks.Select(DotNetSdkService.TargetFrameworkMajor).Max() ?? 0;
		}

		/// <summary>What the .NET CLI makes of its commands that MSBuild runs, for MSBuild.exe.</summary>
		internal static IReadOnlyList<string> ToMSBuildArguments(IReadOnlyList<string> dotnetArguments)
		{
			string command = dotnetArguments[0];
			var result = new List<string>();
			bool restore = command is "build" or "publish";
			string target = command switch {
				"msbuild" => null,
				"restore" => "Restore",
				"build" => "Build",
				"clean" => "Clean",
				"publish" => "Publish",
				_ => throw new ArgumentException("Not a command of MSBuild: " + command),
			};
			for (int i = 1; i < dotnetArguments.Count; i++) {
				string argument = dotnetArguments[i];
				switch (command == "msbuild" && argument != "--nologo" ? null : argument) {
					case "--nologo":
						result.Add("-nologo");
						break;
					case "--no-restore":
						restore = false;
						break;
					case "--no-incremental":
						target = "Rebuild";
						break;
					case "-c" or "--configuration":
						result.Add("-p:Configuration=" + dotnetArguments[++i]);
						break;
					case "-f" or "--framework":
						result.Add("-p:TargetFramework=" + dotnetArguments[++i]);
						break;
					case "-r" or "--runtime":
						result.Add("-p:RuntimeIdentifier=" + dotnetArguments[++i]);
						result.Add("-p:_CommandLineDefinedRuntimeIdentifier=true");
						break;
					case "--self-contained":
						result.Add("-p:SelfContained=" + dotnetArguments[++i]);
						result.Add("-p:_CommandLineDefinedSelfContained=true");
						break;
					case "--output":
						// With a slash at the end, as MSBuild wants a folder; a backslash would escape the quote after it.
						string folder = dotnetArguments[++i].Replace('\\', '/').TrimEnd('/') + "/";
						result.Add((command == "publish" ? "-p:PublishDir=" : "-p:OutputPath=") + folder.Replace("%", "%25").Replace(";", "%3B"));
						result.Add("-p:_CommandLineDefinedOutputPath=true");
						break;
					default:
						result.Add(argument);
						break;
				}
			}
			if (command == "publish")
				result.Add("-p:_IsPublishing=true");
			if (target != null)
				result.Add("-t:" + target);
			if (restore)
				result.Add("-restore");
			bool Has(params string[] names) => result.Any(argument => names.Any(name => argument.Equals(name, StringComparison.OrdinalIgnoreCase) || argument.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)));
			if (!Has("-nologo"))
				result.Add("-nologo");
			if (!Has("-m", "-maxcpucount"))
				result.Add("-m");
			if (!Has("-v", "-verbosity"))
				result.Add("-v:m");
			return result;
		}

		/// <summary>One line for the output of a build; null when the .NET CLI builds.</summary>
		internal static string DescribeForOutput()
		{
			if (!BuildsDotNetProjects)
				return null;
			try {
				var tools = Require();
				return DotNetSdkService.Localized("Build.VisualStudio.Using", "Building with MSBuild {0} of {1} at {2}.", tools.MSBuildVersion, tools.Name, tools.RootPath);
			} catch (InvalidOperationException ex) {
				return ex.Message;
			}
		}
	}
}
