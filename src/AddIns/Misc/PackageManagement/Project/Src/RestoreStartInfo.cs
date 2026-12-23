// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Diagnostics;
using System.IO;

using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.PackageManagement
{
	/// <summary>How the package manager launches <c>dotnet restore</c>: only with the SDK selected for the project.</summary>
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
			startInfo.ArgumentList.Add("restore");
			startInfo.ArgumentList.Add(projectFile);
			return startInfo;
		}
	}
}
