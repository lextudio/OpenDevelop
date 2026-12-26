// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Starts a source generator or analyzer project the way Visual Studio's <c>DebugRoslynComponent</c> launch profile does:
	/// the compiler of the selected .NET SDK compiles the profile's <c>targetProject</c> with the command line MSBuild would
	/// give it, so the component runs, and stops at its breakpoints, inside that compiler process.
	/// </summary>
	public static class RoslynComponentLaunch
	{
		/// <summary>The item lists the C# and Visual Basic compile targets fill when <c>ProvideCommandLineArgs</c> is set.</summary>
		static readonly string[] CommandLineItems = { "CscCommandLineArgs", "VbcCommandLineArgs" };

		/// <summary>Reports a start that could not be prepared the same way a start the debugger could not make is reported.</summary>
		public static void Start(CompilableProject project, LaunchSettingsProfile profile, bool withDebugging)
		{
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return;
			}
			BaseDebuggerService.PrintDebugMessage("> Reading the compiler command line of " + Path.GetFileNameWithoutExtension(profile.TargetProject) + "...\n");
			Task<ProcessStartInfo> preparing;
			try {
				preparing = CreateStartInfoAsync(project, profile);
			} catch (ProjectStartException ex) {
				preparing = Task.FromException<ProcessStartInfo>(ex);
			}
			preparing.ContinueWith(task => SD.MainThread.InvokeAsyncAndForget(() => {
				if (task.Exception != null) {
					string message = task.Exception.GetBaseException().Message;
					BaseDebuggerService.PrintDebugMessage("ERROR: " + message + "\n");
					if (withDebugging)
						BaseDebuggerService.ActivateDebugCategory();
					else
						SD.MessageService.ShowError(message);
				} else if (withDebugging) {
					SD.Debugger.Start(task.Result);
				} else {
					SD.Debugger.StartWithoutDebugging(task.Result);
				}
			}), TaskScheduler.Default);
		}

		/// <summary>
		/// The compiler's start info for <paramref name="profile"/>. What it needs from the project is read before the first
		/// await, on the caller's thread; the MSBuild query runs after it.
		/// </summary>
		/// <exception cref="ProjectStartException">No target project, no SDK, or MSBuild gave no command line.</exception>
		public static async Task<ProcessStartInfo> CreateStartInfoAsync(CompilableProject project, LaunchSettingsProfile profile)
		{
			string componentDirectory = project.Directory.ToString();
			if (string.IsNullOrWhiteSpace(profile.TargetProject))
				throw new ProjectStartException("Launch profile '" + profile.Name + "' names no targetProject to compile with " + project.Name + ".");
			string target = Path.GetFullPath(Environment.ExpandEnvironmentVariables(profile.TargetProject), componentDirectory);
			if (!File.Exists(target))
				throw new ProjectStartException("The target project " + target + " of launch profile '" + profile.Name + "' does not exist.");
			var choice = DotNetSdkService.ResolveSdkForProject(project);
			if (choice?.Sdk?.RootPath == null || string.IsNullOrEmpty(choice.Version))
				throw new ProjectStartException("No .NET SDK is selected in Tools > Options > .NET SDK to compile " + Path.GetFileName(target) + " with.");
			string root = choice.Sdk.RootPath;
			string dotnet = choice.Sdk.DotnetExecutablePath;
			if (string.IsNullOrEmpty(dotnet) || !File.Exists(dotnet))
				dotnet = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
			string compilers = Path.Combine(root, "sdk", choice.Version, "Roslyn", "bincore");
			string configuration = project.ActiveConfiguration.Configuration ?? "Debug";

			string output = await QueryCommandLineAsync(dotnet, root, target, configuration).ConfigureAwait(false);
			var (compiler, arguments) = ParseCommandLine(output, target);
			string compilerPath = Path.Combine(compilers, compiler + ".dll");
			if (!File.Exists(compilerPath))
				throw new ProjectStartException("The compiler " + compilerPath + " of the selected .NET SDK was not found.");
			string targetDirectory = Path.GetDirectoryName(target);
			string responseFile = Path.Combine(targetDirectory, "obj", "opendevelop-roslyn-component.rsp");
			WriteResponseFile(responseFile, arguments);

			var psi = new ProcessStartInfo(compilerPath) { UseShellExecute = false, WorkingDirectory = targetDirectory };
			// The compiler's own .rsp beside it would add its default references a second time; MSBuild passes /noconfig on the
			// command line too, as a switch the compiler ignores inside a response file.
			psi.Arguments = "/noconfig @\"" + responseFile + "\"";
			DotNetStartBehavior.RemoveHostBuildEnvironment(psi);
			// The SDK's compiler runs on that SDK's runtime: its own dotnet hosts it, under the debugger and without it.
			psi.Environment["DOTNET_ROOT"] = root;
			profile.ApplyTo(psi, componentDirectory, argumentsConfigured: true, workingDirectoryConfigured: false);
			return psi;
		}

		/// <summary>
		/// Runs the target project's compile targets without the compiler (what design-time builds do), so its item list holds
		/// the command line. <c>NonExistentFile</c> stands in for an output that never exists, so an up-to-date project still
		/// runs the compile target and fills the list.
		/// </summary>
		static async Task<string> QueryCommandLineAsync(string dotnet, string sdkRoot, string target, string configuration)
		{
			var info = new ProcessStartInfo(dotnet) {
				UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
				WorkingDirectory = Path.GetDirectoryName(target),
			};
			foreach (string argument in QueryArguments(target, configuration))
				info.ArgumentList.Add(argument);
			foreach (string name in new[] { "DOTNET_ROOT", "DOTNET_HOST_PATH", "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBuildEnableWorkloadResolver", "MSBUILD_EXE_PATH" })
				info.Environment.Remove(name);
			info.Environment["DOTNET_ROOT"] = sdkRoot;
			using var process = Process.Start(info) ?? throw new ProjectStartException("Could not start " + dotnet + ".");
			var standardOutput = process.StandardOutput.ReadToEndAsync();
			var standardError = process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync().ConfigureAwait(false);
			string output = await standardOutput.ConfigureAwait(false);
			string error = await standardError.ConfigureAwait(false);
			if (process.ExitCode != 0)
				throw new ProjectStartException("MSBuild could not prepare " + Path.GetFileName(target) + " for the compiler:\n" + Tail(output + error));
			return output;
		}

		public static IReadOnlyList<string> QueryArguments(string target, string configuration) => new[] {
			"msbuild", target, "-restore", "-nologo", "-t:Compile", "-p:Configuration=" + configuration,
			"-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true",
			"-p:NonExistentFile=__NonExistentSubDir__" + Path.DirectorySeparatorChar + "__NonExistentFile__",
			"-getItem:" + string.Join(",", CommandLineItems),
		};

		/// <summary>The compiler (<c>csc</c> or <c>vbc</c>) and its arguments from the JSON that <c>-getItem</c> printed.</summary>
		/// <exception cref="ProjectStartException">Neither list has entries: the project is not C# or Visual Basic, or it did not evaluate.</exception>
		public static (string Compiler, IReadOnlyList<string> Arguments) ParseCommandLine(string msbuildJson, string target)
		{
			int start = msbuildJson?.IndexOf('{') ?? -1;
			if (start >= 0) {
				try {
					string json = msbuildJson.Substring(start);
					foreach (string item in CommandLineItems) {
						var arguments = MSBuildGetItemOutput.ParseItemIdentities(json, item);
						if (arguments.Count > 0)
							return (item == "VbcCommandLineArgs" ? "vbc" : "csc", arguments);
					}
				} catch (System.Text.Json.JsonException) {
				}
			}
			throw new ProjectStartException("MSBuild gave no compiler command line for " + Path.GetFileName(target) + "; only C# and Visual Basic projects can host a Roslyn component.");
		}

		/// <summary>One argument a line, as MSBuild gave them (quoted already where they need it); /noconfig is left to the command line.</summary>
		public static void WriteResponseFile(string path, IEnumerable<string> arguments)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			var lines = arguments.Where(a => !string.Equals(a, "/noconfig", StringComparison.OrdinalIgnoreCase));
			File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
		}

		static string Tail(string text) => text.Length > 4000 ? text.Substring(text.Length - 4000) : text;
	}
}
