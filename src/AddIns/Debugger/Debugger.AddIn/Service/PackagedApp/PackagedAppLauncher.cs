using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.PackagedApp
{
	/// <summary>
	/// Starts a packaged (MSIX) WinUI project with package identity: <c>winapp run</c> builds it, registers the
	/// loose-layout development package and activates it, and the debugger attaches to the process it reports.
	/// Everything that can be decided without starting anything (is it packaged, is the CLI usable, is Developer
	/// Mode on) is decided first, so a missing prerequisite is one clear message before any build.
	/// </summary>
	public static class PackagedAppLauncher
	{
		/// <summary>
		/// Handles the start of <paramref name="project"/> when it is a packaged WinUI project. Returns false when it is
		/// not, and the caller starts it as before. Returns true when the start was handled here, also when it only
		/// reported why it cannot start.
		/// </summary>
		public static bool TryStart(IProject project, bool withDebugging)
		{
			var msbuild = project as MSBuildBasedProject;
			if (!PackagedAppLaunchAdvisor.IsPackagedProject(msbuild))
				return false;

			_ = SD.JoinableTaskFactory.RunAsync(() => StartAsync(msbuild, withDebugging));
			return true;
		}

		// Several startup projects start one after another (DebugCommands.StartMultiple), but each packaged start is
		// asynchronous. Two winapp runs would build the same solution at once and fight over its outputs, so they queue.
		static readonly System.Threading.SemaphoreSlim startGate = new System.Threading.SemaphoreSlim(1, 1);

		static async Task StartAsync(MSBuildBasedProject project, bool withDebugging)
		{
			await startGate.WaitAsync().ConfigureAwait(false);
			try {
				await StartCoreAsync(project, withDebugging).ConfigureAwait(false);
			} finally {
				startGate.Release();
			}
		}

		static async Task StartCoreAsync(MSBuildBasedProject project, bool withDebugging)
		{
			try {
				// Finding the CLI and asking it for its version starts a process: not on the UI thread.
				var (cliPath, cliVersion) = await Task.Run(() => {
					string path = WinAppCli.FindExecutable(WinAppCli.DefaultSearchDirectories());
					return (path, path == null ? null : ReadVersion(path));
				}).ConfigureAwait(false);
				string message = PackagedAppLaunchAdvisor.GetCliMessage(project.Name, cliPath, cliVersion)
					?? PackagedAppLaunchAdvisor.GetBlockingMessage(project);
				if (message != null) {
					await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
					Report(message, withDebugging, isError: true);
					return;
				}

				string configuration = project.GetEvaluatedProperty("Configuration");
				string platform = project.GetEvaluatedProperty("Platform");
				// Under the debugger the app is only built and registered here: it is then started suspended (below), so the
				// debugger is attached before its first instruction and startup code can be debugged.
				var psi = CreateStartInfo(project, cliPath, configuration, platform, launch: !withDebugging);
				Report("> Starting " + project.Name + " with package identity (winapp run)...", withDebugging, isError: false);

				var (exitCode, output, errors) = await Task.Run(() => RunProcess(psi)).ConfigureAwait(false);
				var result = WinAppCli.ParseRunOutput(output);

				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				bool usable = withDebugging ? result?.AppUserModelId != null : result?.ProcessId != null;
				if (exitCode != 0 || result == null || !usable) {
					Report("winapp run failed" + (exitCode != 0 ? " (exit code " + exitCode + ")" : "") + ": "
						+ (result?.Error ?? Tail(errors.Length > 0 ? errors : output)), withDebugging, isError: true);
					return;
				}

				if (!withDebugging) {
					Report("> " + (result.AppUserModelId ?? project.Name) + " started (process " + result.ProcessId + ").", withDebugging, isError: false);
					return;
				}

				StagePdbs(project);
				var app = await PackagedAppActivation.ActivateSuspendedAsync(result.AppUserModelId, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
				Report("> " + result.AppUserModelId + " started suspended (process " + app.ProcessId + ").", withDebugging, isError: false);
				try {
					using (var process = Process.GetProcessById(app.ProcessId))
						{
						SD.Debugger.AttachToStoppedProcess(process, app.ThreadId);
						// The process exists and the adapter resumes it, so the debug setting has done its job.
						app.Release();
					}
				} catch {
					app.Abandon();
					throw;
				}
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				Report("Could not start " + project.Name + " with package identity: " + ex.Message, withDebugging, isError: true);
			}
		}

		// The staged AppX folder has no PDBs; without them user code has no symbols and breakpoints do not bind.
		static void StagePdbs(MSBuildBasedProject project)
		{
			try {
				string output = (project as CompilableProject)?.OutputAssemblyFullPath?.ToString();
				string buildOutput = string.IsNullOrEmpty(output) ? null : Path.GetDirectoryName(output);
				string layout = LooseLayoutSymbols.GetLayoutFolder(buildOutput);
				if (layout == null)
					return;
				int copied = LooseLayoutSymbols.StagePdbs(buildOutput, layout);
				if (copied > 0)
					BaseDebuggerService.PrintDebugMessage("> Copied " + copied + " symbol file(s) into " + layout + "\n");
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
				BaseDebuggerService.PrintDebugMessage("> Could not stage symbol files: " + ex.Message + "\n");
			}
		}

		/// <summary>
		/// winapp builds with the dotnet it finds, so the project's own SDK is put first: the one selected in
		/// Tools > Options, never whatever the IDE inherited (see DotNetStartBehavior).
		/// </summary>
		internal static ProcessStartInfo CreateStartInfo(MSBuildBasedProject project, string cliPath, string configuration, string platform, bool launch = true)
		{
			var psi = new ProcessStartInfo(cliPath) {
				WorkingDirectory = project.Directory.ToString(),
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true
			};
			foreach (string argument in WinAppCli.BuildRunArguments(project.FileName.ToString(), configuration, platform, launch))
				psi.ArgumentList.Add(argument);
			DotNetStartBehavior.RemoveHostBuildEnvironment(psi);
			var choice = ICSharpCode.SharpDevelop.Project.Sdk.DotNetSdkService.ResolveSdkForProject(project);
			string root = choice?.Sdk?.RootPath;
			if (!string.IsNullOrEmpty(root)) {
				psi.Environment["DOTNET_ROOT"] = root;
				psi.Environment["PATH"] = root + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
			}
			psi.Environment["WINAPP_CLI_TELEMETRY_OPTOUT"] = "1";
			return psi;
		}

		static Version ReadVersion(string cliPath)
		{
			try {
				var psi = new ProcessStartInfo(cliPath, "--version") {
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					UseShellExecute = false,
					CreateNoWindow = true
				};
				psi.Environment["WINAPP_CLI_TELEMETRY_OPTOUT"] = "1";
				var (exitCode, output, _) = RunProcess(psi, timeoutMilliseconds: 20000);
				return exitCode == 0 ? WinAppCli.ParseVersion(output) : null;
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
				return null;
			}
		}

		static (int ExitCode, string Output, string Errors) RunProcess(ProcessStartInfo psi, int timeoutMilliseconds = 15 * 60 * 1000)
		{
			using (var process = Process.Start(psi)) {
				var output = new StringBuilder();
				var errors = new StringBuilder();
				process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
				process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
				if (!process.WaitForExit(timeoutMilliseconds)) {
					try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
					return (-1, output.ToString(), errors + "timed out");
				}
				process.WaitForExit();
				return (process.ExitCode, output.ToString(), errors.ToString());
			}
		}

		static string Tail(string text, int lines = 12)
		{
			var all = (text ?? string.Empty).Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0).ToList();
			return string.Join(Environment.NewLine, all.Skip(Math.Max(0, all.Count - lines)));
		}

		static void Report(string message, bool withDebugging, bool isError)
		{
			if (withDebugging) {
				BaseDebuggerService.PrintDebugMessage((isError ? "ERROR: " : string.Empty) + message + "\n");
				if (isError)
					BaseDebuggerService.ActivateDebugCategory();
			} else if (isError) {
				SD.MessageService.ShowError(message);
			}
		}
	}
}
