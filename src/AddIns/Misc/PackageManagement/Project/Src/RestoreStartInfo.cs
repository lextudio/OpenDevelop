// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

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
		public static ProcessStartInfo Create(DotNetSdkService.SdkChoice choice, string projectFile, string workingDirectory = null)
		{
			var startInfo = new ProcessStartInfo(choice.Sdk.DotnetExecutablePath) {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(projectFile),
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
		/// <param name="lineRead">Called with a line of the output as soon as it is there; when several come at once, with the last of them.</param>
		public static string Run(string projectFile, ILogger logger, DotNetSdkService.SdkChoice choice, Action<string> lineRead = null)
		{
			return Run(projectFile, null, logger, choice, lineRead, out _);
		}

		/// <summary>
		/// Restores the projects with one start of <c>dotnet</c>, each for itself, so that one that fails does not stop the
		/// others. Returns why each project failed; the key is empty for a failure that names no project.
		/// </summary>
		public static IReadOnlyDictionary<string, string> RunAll(IReadOnlyList<string> projectFiles, ILogger logger, DotNetSdkService.SdkChoice choice, Action<string> lineRead = null)
		{
			var failures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			string file = Path.Combine(Path.GetTempPath(), "OpenDevelop-restore-" + Guid.NewGuid().ToString("N") + ".proj");
			try {
				File.WriteAllText(file, CreateRestoreAllProject(projectFiles));
				string failure = Run(file, Path.GetDirectoryName(projectFiles[0]), logger, choice, lineRead, out string output);
				if (failure != null) {
					string[] errors = SplitLines(output).Where(line => line.Contains(": error ", StringComparison.OrdinalIgnoreCase)).ToArray();
					foreach (string projectFile in projectFiles) {
						string error = errors.FirstOrDefault(line => line.Contains(projectFile, StringComparison.OrdinalIgnoreCase));
						if (error != null)
							failures[projectFile] = error;
					}
					if (failures.Count == 0)
						failures[string.Empty] = failure;
				}
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				failures[string.Empty] = ex.Message;
			} finally {
				try {
					File.Delete(file);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					// A small file in the folder for temporary files.
				}
			}
			return failures;
		}

		/// <summary>One project after the other: projects that share a referenced project would write its assets file at the same time.</summary>
		internal static string CreateRestoreAllProject(IEnumerable<string> projectFiles)
		{
			return new XElement("Project",
				new XElement("ItemGroup", projectFiles.Select(file => new XElement("ProjectToRestore",
					new XAttribute("Include", Microsoft.Build.Evaluation.ProjectCollection.Escape(file))))),
				new XElement("Target", new XAttribute("Name", "Restore"),
					new XElement("MSBuild",
						new XAttribute("Projects", "%(ProjectToRestore.FullPath)"),
						new XAttribute("Targets", "Restore"),
						new XAttribute("ContinueOnError", "ErrorAndContinue")))).ToString();
		}

		static string Run(string projectFile, string workingDirectory, ILogger logger, DotNetSdkService.SdkChoice choice, Action<string> lineRead, out string output)
		{
			output = string.Empty;
			try {
				if (choice?.Sdk == null || string.IsNullOrEmpty(choice.Version)) {
					logger?.Log(MessageLevel.Warning, NoSdk);
					return NoSdk;
				}
				if (!WorkspaceTrust.Demand(TrustCapability.ExecuteBuild))
					return WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild);
				ProcessStartInfo startInfo = Create(choice, projectFile, workingDirectory);
				// No --source: dotnet restore uses the sources NuGet defines for this project (nuget.config in
				// the solution's directory and above, the user's and the machine's), the ones the dialog lists.
				using (IProgramProcess process = ChildProcessStarter.Current.Start(new ProgramProcessStart {
					Executable = startInfo.FileName,
					Arguments = startInfo.ArgumentList.ToArray(),
					WorkingDirectory = startInfo.WorkingDirectory,
					Environment = startInfo.Environment,
					Output = ProgramOutput.Combined, // One stream: read to its end, it cannot block the program on the other one.
				})) {
					using (var reader = new StreamReader(process.StandardOutput))
						output = ReadToEnd(reader, lineRead);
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

		/// <summary>The whole text as the program wrote it.</summary>
		internal static string ReadToEnd(TextReader reader, Action<string> lineRead)
		{
			if (lineRead == null)
				return reader.ReadToEnd();
			var text = new StringBuilder();
			var buffer = new char[4096];
			string rest = string.Empty; // of a line whose end is still to come
			int count;
			while ((count = reader.Read(buffer, 0, buffer.Length)) > 0) {
				text.Append(buffer, 0, count);
				rest += new string(buffer, 0, count);
				int end = rest.LastIndexOf('\n');
				if (end < 0)
					continue;
				string line = SplitLines(rest.Substring(0, end)).LastOrDefault();
				rest = rest.Substring(end + 1);
				if (line != null)
					lineRead(line);
			}
			return text.ToString();
		}

		static string[] SplitLines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		/// <summary>The first line that names an error, else the first one.</summary>
		static string DescribeRestoreFailure(int exitCode, string output)
		{
			string[] lines = SplitLines(output);
			string line = lines.FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? lines.FirstOrDefault();
			return "dotnet restore exited with code " + exitCode + (string.IsNullOrEmpty(line) ? "" : ": " + line);
		}
	}
}
