// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Sdk;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	/// <summary>How the package manager launches <c>dotnet restore</c>: only with the SDK selected for the project, and with the MSBuild of Visual Studio when that builds the projects.</summary>
	static class RestoreStartInfo
	{
		public const string NoSdk = "No usable .NET SDK is selected for restore. Select one in Tools > Options > .NET SDK.";

		/// <summary>Environment variables a child restore must not inherit from the IDE process or the user's shell.</summary>
		static readonly string[] InheritedToolsetVariables = {
			"DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X86", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_HOST_PATH", "DOTNET_MULTILEVEL_LOOKUP",
			"MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBuildExtensionsPath32", "MSBuildExtensionsPath64",
			"MSBuildToolsPath", "MSBuildToolsVersion", "MSBuildEnableWorkloadResolver",
			"MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBUILD_EXE_PATH"
		};

		/// <summary>
		/// Launches the selected SDK's own absolute <c>dotnet</c> (never <c>PATH</c>/Homebrew). The IDE process hosts MSBuild
		/// with the SDK fixed at application startup; a child restore must instead use only the SDK selected for this
		/// project, and inherited variables could otherwise splice a startup/Homebrew toolset into the selected host.
		/// </summary>
		public static ProcessStartInfo Create(DotNetSdkService.SdkChoice choice, string projectFile)
		{
			var startInfo = new ProcessStartInfo(choice.Sdk.DotnetExecutablePath) {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = Path.GetDirectoryName(projectFile),
			};
			foreach (string name in InheritedToolsetVariables) {
				startInfo.Environment.Remove(name);
			}
			foreach (var variable in DotNetSdkService.GetEnvironmentVariablesFor(choice.Sdk, choice.Version)) {
				if (string.Equals(variable.Key, "DOTNET_ROOT", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(variable.Key, "DOTNET_HOST_PATH", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(variable.Key, "MSBuildSDKsPath", StringComparison.OrdinalIgnoreCase)) {
					startInfo.Environment[variable.Key] = variable.Value;
				}
			}
			var (executable, arguments) = VisualStudioBuildTools.GetProgram(choice, new[] { "restore", projectFile }, startInfo.Environment);
			startInfo.FileName = executable;
			foreach (string argument in arguments)
				startInfo.ArgumentList.Add(argument);
			return startInfo;
		}

		/// <summary>Restores the project and returns when that is done: null on success, otherwise why it failed (also sent to the logger).</summary>
		public static string Run(string projectFile, ILogger logger, DotNetSdkService.SdkChoice choice)
		{
			try {
				if (choice?.Sdk == null || string.IsNullOrEmpty(choice.Version)) {
					logger?.Log(MessageLevel.Warning, NoSdk);
					return NoSdk;
				}
				if (!WorkspaceTrust.Demand(TrustCapability.ExecuteBuild))
					return WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild);
				ProcessStartInfo startInfo = Create(choice, projectFile);
				// No --source: dotnet restore uses the sources NuGet defines for this project (nuget.config in
				// the solution's directory and above, the user's and the machine's), the ones the dialog lists.
				using (IProgramProcess process = ChildProcessStarter.Current.Start(new ProgramProcessStart {
					Executable = startInfo.FileName,
					Arguments = startInfo.ArgumentList.ToArray(),
					WorkingDirectory = startInfo.WorkingDirectory,
					Environment = startInfo.Environment,
					Output = ProgramOutput.Combined, // One stream: read to its end, it cannot block the program on the other one.
				})) {
					string output;
					using (var reader = new StreamReader(process.StandardOutput))
						output = reader.ReadToEnd();
					process.WaitForExit(System.Threading.Timeout.Infinite);
					int exitCode = process.Exit.GetAwaiter().GetResult();
					if (!string.IsNullOrWhiteSpace(output)) {
						logger?.Log(exitCode == 0 ? MessageLevel.Info : MessageLevel.Warning, output);
					}
					return exitCode == 0 ? null : DescribeRestoreFailure(exitCode, output);
				}
			} catch (Exception ex) {
				logger?.Log(MessageLevel.Warning, "Unable to restore the packages of '{0}': {1}", projectFile, ex.Message);
				return ex.Message;
			}
		}

		/// <summary>The first line that names an error, else the first one.</summary>
		static string DescribeRestoreFailure(int exitCode, string output)
		{
			string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			string line = lines.FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? lines.FirstOrDefault();
			return "dotnet restore exited with code " + exitCode + (string.IsNullOrEmpty(line) ? "" : ": " + line);
		}
	}
}
