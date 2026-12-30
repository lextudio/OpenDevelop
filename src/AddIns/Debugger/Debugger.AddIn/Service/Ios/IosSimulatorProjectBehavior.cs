using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn.Ios.Signing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Designer.Devices;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.Ios
{
	/// <summary>
	/// Runs and debugs a project whose active target framework is net11.0-ios or later in the iOS
	/// Simulator: builds that framework for the simulator, installs it, starts it (stopped, when
	/// debugging) and hands the process to the DAP debugger. When the project's choice is a physical device, the app is built
	/// for it with SharpDbg's agent inside (<see cref="IosDeviceDebugSession"/>). Any other active framework keeps the
	/// project's normal start behavior.
	/// </summary>
	public sealed class IosSimulatorProjectBehavior : ProjectBehavior
	{
		/// <summary>Project preference naming the simulator (a simctl UDID) or the physical device to use.</summary>
		public const string SimulatorPreferenceKey = "IosSimulatorUdid";

		static int starting;

		// When the IDE last built each project successfully (start and end), so that F5 - whose build-before-run already
		// wrote the simulator bundle, the iOS SDK's default RID on this Mac - does not pay for a second, no-op build
		static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> buildStarts = new(StringComparer.OrdinalIgnoreCase);
		static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Started, DateTime Finished)> successfulBuilds = new(StringComparer.OrdinalIgnoreCase);
		static readonly TimeSpan RecentBuild = TimeSpan.FromMinutes(2);

		static int buildTrackingStarted;

		// The first behavior subscribes, once per process; static helpers stay usable without the IDE's services
		public IosSimulatorProjectBehavior()
		{
			if (Interlocked.Exchange(ref buildTrackingStarted, 1) == 1)
				return;
			SD.BuildService.BuildStarted += (sender, e) => {
				foreach (var project in e.Projects ?? Array.Empty<IProject>())
					buildStarts[project.FileName.ToString()] = DateTime.UtcNow;
			};
			SD.BuildService.BuildFinished += (sender, e) => {
				foreach (var project in e.Projects ?? Array.Empty<IProject>()) {
					var key = project.FileName.ToString();
					if (e.Results?.Result == BuildResultCode.Success && buildStarts.TryGetValue(key, out var started))
						successfulBuilds[key] = (started, DateTime.UtcNow);
					else
						successfulBuilds.TryRemove(key, out _);
				}
			};
		}

		string ActiveIosTargetFramework {
			get {
				var targetFramework = ProjectTargetFrameworkService.GetActiveTargetFramework(Project);
				return IosSimulatorDebugSupport.IsDebuggableTargetFramework(targetFramework) ? targetFramework : null;
			}
		}

		public override bool IsStartable => ActiveIosTargetFramework != null || base.IsStartable;

		public override void Start(bool withDebugging)
		{
			var targetFramework = ActiveIosTargetFramework;
			if (targetFramework == null) {
				base.Start(withDebugging);
				return;
			}
			if (withDebugging && SD.Debugger.IsDebugging && !StartupRun.IsStarting) {
				SD.MessageService.ShowMessage("${res:XML.MainMenu.DebugMenu.Error.IsDebugging}");
				return;
			}
			if (Interlocked.Exchange(ref starting, 1) == 1) {
				BaseDebuggerService.PrintDebugMessage("> An iOS launch is already in progress.\n");
				return;
			}
			BaseDebuggerService.ActivateDebugCategory();
			StartAsync(targetFramework, withDebugging).ContinueWith(task => {
				Interlocked.Exchange(ref starting, 0);
				if (task.Exception != null)
					BaseDebuggerService.PrintDebugMessage("ERROR: " + task.Exception.GetBaseException().Message + "\n");
			}, TaskScheduler.Default);
		}

		async Task StartAsync(string targetFramework, bool withDebugging)
		{
			var cancellationToken = CancellationToken.None;
			var configuration = Project.ActiveConfiguration.Configuration ?? "Debug";
			var assemblyName = (Project as MSBuildBasedProject)?.GetEvaluatedProperty("AssemblyName") ?? Path.GetFileNameWithoutExtension(Project.FileName.ToString());

			var projectDirectory = Project.Directory.ToString();
			var chosen = Project.Preferences.Get(SimulatorPreferenceKey, string.Empty);
			if (IosDevice.IsDeviceUdid(chosen)
				&& !await StartOnDeviceAsync(chosen, targetFramework, configuration, assemblyName, withDebugging, cancellationToken).ConfigureAwait(false))
				chosen = string.Empty;
			if (IosDevice.IsDeviceUdid(chosen))
				return;
			var builtBundle = IosSimulatorDebugSupport.FindAppBundle(projectDirectory, configuration, targetFramework, assemblyName);
			if (successfulBuilds.TryGetValue(Project.FileName.ToString(), out var build)
				&& IosSimulatorDebugSupport.IsFreshBuild(builtBundle, build.Started, build.Finished, DateTime.UtcNow, RecentBuild)) {
				BaseDebuggerService.PrintDebugMessage("> Using the simulator bundle the IDE just built for " + Project.Name + ".\n");
			} else {
				BaseDebuggerService.PrintDebugMessage("> Building " + Project.Name + " (" + targetFramework + ", " + IosSimulatorDebugSupport.RuntimeIdentifier + ")...\n");
				await BuildAsync(targetFramework, IosSimulatorDebugSupport.RuntimeIdentifier, configuration, null, cancellationToken).ConfigureAwait(false);
			}
			var appBundle = IosSimulatorDebugSupport.FindAppBundle(projectDirectory, configuration, targetFramework, assemblyName)
				?? throw new FileNotFoundException("The build produced no .app bundle for " + targetFramework + ".");
			var bundleId = await IosSimulatorDebugSupport.ReadBundleIdAsync(appBundle, cancellationToken).ConfigureAwait(false);

			var simulator = await SelectSimulatorAsync(cancellationToken).ConfigureAwait(false);
			var udid = SimctlUdid(simulator);
			BaseDebuggerService.PrintDebugMessage("> Installing on " + simulator.Name + " (iOS " + simulator.RuntimeVersion + ")...\n");
			await IosSimulatorDebugSupport.BootAndInstallAsync(udid, appBundle, cancellationToken).ConfigureAwait(false);

			if (!withDebugging) {
				var runningId = await IosSimulatorDebugSupport.LaunchAsync(udid, bundleId, stopped: false, cancellationToken).ConfigureAwait(false);
				BaseDebuggerService.PrintDebugMessage("> Started " + bundleId + " (process " + runningId + ").\n");
				return;
			}

			// Everything that can fail without the app comes first: a launch stopped for the debugger stays stopped
			var debuggerLibraries = await IosSimulatorDebugSupport.PrepareDebuggerLibrariesAsync(appBundle, cancellationToken).ConfigureAwait(false);
			var processId = await IosSimulatorDebugSupport.LaunchAsync(udid, bundleId, stopped: true, cancellationToken).ConfigureAwait(false);
			string containerTemp;
			try {
				containerTemp = await IosSimulatorDebugSupport.GetContainerTempDirectoryAsync(udid, bundleId, cancellationToken).ConfigureAwait(false);
			} catch (Exception) {
				await IosSimulatorDebugSupport.TerminateAsync(udid, bundleId).ConfigureAwait(false);
				throw;
			}
			BaseDebuggerService.PrintDebugMessage("> Started " + bundleId + " stopped (process " + processId + "); attaching...\n");
			SD.MainThread.InvokeAsyncAndForget(() => {
				// A session another start began while this one was building refuses the attach; end the stopped app then
				if (SD.Debugger is not WindowsDebugger debugger) {
					BaseDebuggerService.PrintDebugMessage("ERROR: The active debugger cannot debug iOS Simulator apps.\n");
					IosSimulatorDebugSupport.TerminateAsync(udid, bundleId).FireAndForget();
				} else if (!debugger.StartIosSimulatorDebugging(processId, debuggerLibraries, containerTemp, () => Start(true))) {
					IosSimulatorDebugSupport.TerminateAsync(udid, bundleId).FireAndForget();
				}
			});
		}

		/// <summary>Never falls back to a simulator by itself: the user chose a device, which may only have to be plugged in.</summary>
		/// <returns>False when the user wants a simulator this time, because the app cannot be signed for the device yet.</returns>
		async Task<bool> StartOnDeviceAsync(string udid, string targetFramework, string configuration, string assemblyName, bool withDebugging, CancellationToken cancellationToken)
		{
			var device = (await IosDevices.RefreshAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(d => string.Equals(d.Udid, udid, StringComparison.OrdinalIgnoreCase));
			if (device is not { IsConnected: true })
				throw new InvalidOperationException((device?.Name ?? "The chosen iOS device") + " is not connected. Connect it with a USB cable or to the same Wi-Fi network and unlock it, or choose another one in the Debug menu.");
			var signing = await IosSigning.PrepareAsync(Project, device, BaseDebuggerService.PrintDebugMessage, cancellationToken).ConfigureAwait(false);
			if (signing == null) {
				BaseDebuggerService.PrintDebugMessage("> Cancelled: " + Project.Name + " is not signed for " + device.Name + ".\n");
				return true;
			}
			if (signing.UsesSimulator)
				return false;
			string temporary = Path.Combine(Path.GetTempPath(), "opendevelop-ios-" + Guid.NewGuid().ToString("N"));
			try {
				string injection = null;
				if (withDebugging || signing.ProfileUuid != null) {
					string agent = withDebugging ? Path.Combine(Path.GetDirectoryName(typeof(IosSimulatorProjectBehavior).Assembly.Location), "ios", IosDeviceDebugSession.AgentFileName) : null;
					string existing = (Project as MSBuildBasedProject)?.GetEvaluatedProperty("CustomAfterMicrosoftCommonTargets");
					if (!string.IsNullOrWhiteSpace(existing))
						existing = Path.GetFullPath(existing, Project.Directory.ToString());
					injection = IosDeviceDebugSession.WriteBuildInjection(temporary, agent, existing, signing);
				}
				BaseDebuggerService.PrintDebugMessage("> Building " + Project.Name + " (" + targetFramework + ", " + IosDeviceDebugSession.RuntimeIdentifier + ")...\n");
				await BuildAsync(targetFramework, IosDeviceDebugSession.RuntimeIdentifier, configuration, injection, cancellationToken).ConfigureAwait(false);
			} finally {
				try { Directory.Delete(temporary, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
			}
			var appBundle = IosSimulatorDebugSupport.FindAppBundle(Project.Directory.ToString(), configuration, targetFramework, assemblyName, IosDeviceDebugSession.RuntimeIdentifier)
				?? throw new FileNotFoundException("The build produced no .app bundle for " + targetFramework + ".");
			var bundleId = await IosSimulatorDebugSupport.ReadBundleIdAsync(appBundle, cancellationToken).ConfigureAwait(false);

			BaseDebuggerService.PrintDebugMessage("> Installing on " + device.Name + " (iOS " + device.OSVersion + ")...\n");
			if (!withDebugging) {
				await IosDeviceDebugSession.RunAsync(udid, appBundle, bundleId, cancellationToken).ConfigureAwait(false);
				BaseDebuggerService.PrintDebugMessage("> Started " + bundleId + ".\n");
				return true;
			}
			var session = await IosDeviceDebugSession.StartAsync(udid, appBundle, bundleId, line => BaseDebuggerService.PrintDebugMessage(line + "\n"), cancellationToken).ConfigureAwait(false);
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (SD.Debugger is not WindowsDebugger debugger || !debugger.StartDeviceDebugging(session, () => Start(true)))
					Task.Run(async () => await session.DisposeAsync().ConfigureAwait(false)).FireAndForget();
			});
			return true;
		}

		async Task<Device> SelectSimulatorAsync(CancellationToken cancellationToken)
		{
			var devices = await DeviceService.Default.RefreshAsync(cancellationToken).ConfigureAwait(false);
			var preferred = Project.Preferences.Get(SimulatorPreferenceKey, string.Empty);
			var simulator = SelectSimulator(devices, preferred);
			return simulator ?? throw new InvalidOperationException("No iOS Simulator is available. Create one in Xcode or the Device Manager.");
		}

		/// <summary>The preferred simulator when it exists, else a booted iPhone, else the iPhone with the newest runtime.</summary>
		public static Device SelectSimulator(IEnumerable<Device> devices, string preferredUdid)
		{
			var simulators = devices.Where(d => d.Platform == DevicePlatform.IosSimulator).ToList();
			return simulators.FirstOrDefault(d => !string.IsNullOrEmpty(preferredUdid)
					&& (string.Equals(d.Id, preferredUdid, StringComparison.OrdinalIgnoreCase) || string.Equals(SimctlUdid(d), preferredUdid, StringComparison.OrdinalIgnoreCase)))
				?? simulators.FirstOrDefault(d => d.State == DeviceState.Booted && d.Family == DeviceFamily.Phone)
				?? simulators.Where(d => d.Family == DeviceFamily.Phone)
					.OrderByDescending(d => Version.TryParse(d.RuntimeVersion, out var version) ? version : new Version(0, 0))
					.FirstOrDefault();
		}

		/// <summary>DeviceService names a simulator "ios:&lt;udid&gt;"; simctl takes the bare UDID.</summary>
		public static string SimctlUdid(Device device) =>
			device.Id.StartsWith("ios:", StringComparison.Ordinal) ? device.Id.Substring(4) : device.Id;

		/// <summary>
		/// The build goes through the CLI of the SDK this project resolves to (a pre-release
		/// SDK 11 for net11.0), not the IDE's in-process MSBuild, which builds no device RID.
		/// </summary>
		/// <param name="injection">An MSBuild file to import after the project, or null.</param>
		async Task BuildAsync(string targetFramework, string runtimeIdentifier, string configuration, string injection, CancellationToken cancellationToken)
		{
			// The restore after opening the solution would replace the project.assets.json that this build restores for its runtime identifier.
			if (SD.GetService<IWorkspaceRestoreService>() is { } restore)
				await restore.WaitForRestoreAsync(cancellationToken).ConfigureAwait(false);
			var sdk = DotNetSdkService.ResolveSdkForProject(Project)?.Sdk;
			var dotnet = sdk?.DotnetExecutablePath;
			if (string.IsNullOrEmpty(dotnet) || !File.Exists(dotnet))
				dotnet = "dotnet";
			var startInfo = new ProcessStartInfo(dotnet) {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = Project.Directory.ToString(),
			};
			foreach (var argument in new[] { "build", Project.FileName.ToString(), "-f", targetFramework, "-r", runtimeIdentifier,
				"-c", configuration, "-nologo", "-v:minimal" })
				startInfo.ArgumentList.Add(argument);
			if (injection != null)
				startInfo.ArgumentList.Add("-p:CustomAfterMicrosoftCommonTargets=" + injection);
			// The IDE's in-process MSBuild settings point at its own SDK and break a child build on another one
			foreach (var name in new[] { "DOTNET_ROOT", "DOTNET_HOST_PATH", "MSBuildSDKsPath", "MSBuildExtensionsPath",
				"MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBuildEnableWorkloadResolver", "MSBUILD_EXE_PATH" })
				startInfo.Environment.Remove(name);
			if (sdk?.RootPath != null)
				startInfo.Environment["DOTNET_ROOT"] = sdk.RootPath;

			using (var process = Process.Start(startInfo) ?? throw new InvalidOperationException("dotnet build could not be started.")) {
				var errors = new List<string>();
				process.OutputDataReceived += (s, e) => {
					if (string.IsNullOrEmpty(e.Data))
						return;
					if (e.Data.Contains(": error ", StringComparison.Ordinal))
						lock (errors) errors.Add(e.Data.Trim());
					BaseDebuggerService.PrintDebugMessage(e.Data + "\n");
				};
				process.ErrorDataReceived += (s, e) => {
					if (!string.IsNullOrEmpty(e.Data))
						BaseDebuggerService.PrintDebugMessage(e.Data + "\n");
				};
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
				if (process.ExitCode != 0)
					throw new InvalidOperationException("The iOS build failed (exit " + process.ExitCode + ")" +
						(errors.Count > 0 ? ": " + errors[0] : "."));
			}
		}
	}

	/// <summary>A project that declares a net11.0-ios or later target framework, on macOS.</summary>
	public static class IosSimulatorProjectCondition
	{
		/// <summary>Checks <paramref name="project"/>, or the current project when it is null.</summary>
		public static bool IsValid(IProject project)
		{
			if (!OperatingSystem.IsMacOS())
				return false;
			project ??= SD.ProjectService.CurrentProject;
			return project != null && ProjectTargetFrameworkService.GetTargetFrameworks(project).Any(IosSimulatorDebugSupport.IsDebuggableTargetFramework);
		}
	}
}
