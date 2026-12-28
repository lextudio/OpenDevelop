using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Debugger.AddIn.Ios
{
	/// <summary>
	/// An app on a physical iOS device with SharpDbg's agent inside. The build puts the agent into the app and signs both; <c>devicectl</c>
	/// starts the app with the environment that makes its runtime load the agent before any managed code, and stays as the app's console; the
	/// agent's port is reached through the USB cable.
	/// </summary>
	public sealed class IosDeviceDebugSession : IDeviceDebugSession
	{
		public const string RuntimeIdentifier = "ios-arm64";
		public const string AgentFileName = "libSharpDbg.IosAgent.dylib";
		const string ProfilerId = "{9DC623E8-C88F-4FD5-AD99-77E67E1D9631}";
		static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);

		readonly CancellationTokenSource ended = new();
		readonly List<string> lastOutput = new();
		readonly int devicePort = RandomNumberGenerator.GetInt32(20000, 60000);
		Process launcher;
		Stream device;
		TcpListener listener;
		int disposed;

		IosDeviceDebugSession() { }

		public string Platform => "iOS";
		public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
		public int HostPort { get; private set; }

		/// <summary>An MSBuild import that puts the agent into the app bundle, where the iOS SDK signs it with the app, and says how to sign.</summary>
		/// <param name="agent">Null to build without the agent.</param>
		public static string WriteBuildInjection(string directory, string agent, string existingTargets, Signing.IosBuildSigning signing = null)
		{
			if (agent != null && !File.Exists(agent))
				throw new FileNotFoundException("This build of OpenDevelop has no debugger agent for iOS devices. The app can still be started without debugging.", agent);
			Directory.CreateDirectory(directory);
			string targets = Path.Combine(directory, "ios-debug.targets");
			string manifest = null;
			if (signing?.ApplicationId != null) {
				// The id in an Info.plist wins over the ApplicationId property; a partial manifest wins over both
				manifest = Path.Combine(directory, "signing.plist");
				new XDocument(new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
					new XElement("key", "CFBundleIdentifier"), new XElement("string", signing.ApplicationId)))).Save(manifest);
			}
			new XDocument(new XElement("Project",
				string.IsNullOrWhiteSpace(existingTargets) || !File.Exists(existingTargets) ? null : new XElement("Import", new XAttribute("Project", existingTargets)),
				signing?.ProfileUuid == null ? null : new XElement("PropertyGroup", new XElement("CodesignProvision", signing.ProfileUuid)),
				manifest == null ? null : new XElement("ItemGroup", new XElement("PartialAppManifest", new XAttribute("Include", manifest), new XAttribute("Overwrite", "true"))),
				agent == null ? null : new XElement("ItemGroup", new XElement("ResolvedFileToPublish", new XAttribute("Include", agent), new XAttribute("RelativePath", AgentFileName),
					new XAttribute("PublishFolderType", "DynamicLibrary"), new XAttribute("CopyToPublishDirectory", "Always"))))).Save(targets);
			return targets;
		}

		/// <summary>Installs the app on the device and starts it, without a debugger.</summary>
		public static async Task RunAsync(string udid, string appBundle, string bundleId, CancellationToken cancellationToken)
		{
			await InstallAsync(udid, appBundle, cancellationToken).ConfigureAwait(false);
			await DeviceCtlAsync(cancellationToken, "device", "process", "launch", "--quiet", "--terminate-existing", "--device", udid, bundleId).ConfigureAwait(false);
		}

		/// <summary>Installs the app, starts it with the agent, and connects to the agent.</summary>
		/// <param name="output">Gets each line the app writes.</param>
		public static async Task<IosDeviceDebugSession> StartAsync(string udid, string appBundle, string bundleId, Action<string> output, CancellationToken cancellationToken)
		{
			await InstallAsync(udid, appBundle, cancellationToken).ConfigureAwait(false);
			var session = new IosDeviceDebugSession();
			try {
				await session.StartCoreAsync(udid, bundleId, output, cancellationToken).ConfigureAwait(false);
				return session;
			} catch {
				await session.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}

		static Task InstallAsync(string udid, string appBundle, CancellationToken cancellationToken) =>
			DeviceCtlAsync(cancellationToken, "device", "install", "app", "--quiet", "--device", udid, appBundle);

		static Task DeviceCtlAsync(CancellationToken cancellationToken, params string[] arguments) =>
			IosSimulatorDebugSupport.RunAsync("/usr/bin/xcrun", arguments.Prepend("devicectl").ToArray(), cancellationToken);

		/// <summary>What the app's environment needs, with the prefix that makes devicectl pass it on: a command line would show the token to every user of this computer.</summary>
		/// <param name="tunnelAddress">Where the agent listens when there is no cable; null for the device's loopback address.</param>
		public static IReadOnlyDictionary<string, string> GetLaunchEnvironment(int port, string token, IPAddress tunnelAddress)
		{
			var environment = new Dictionary<string, string> {
				["DEVICECTL_CHILD_CORECLR_ENABLE_PROFILING"] = "1",
				["DEVICECTL_CHILD_CORECLR_PROFILER"] = ProfilerId,
				["DEVICECTL_CHILD_CORECLR_PROFILER_PATH"] = AgentFileName,
				["DEVICECTL_CHILD_OD_IOS_DEBUG_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
				["DEVICECTL_CHILD_OD_IOS_DEBUG_TOKEN"] = token
			};
			if (tunnelAddress != null)
				environment["DEVICECTL_CHILD_OD_IOS_DEBUG_ADDRESS"] = tunnelAddress.ToString();
			return environment;
		}

		async Task StartCoreAsync(string udid, string bundleId, Action<string> output, CancellationToken cancellationToken)
		{
			// Asked for last: the launch below keeps the tunnel open, which otherwise closes and gets another address
			var tunnelAddress = await UsbMux.FindUsbDeviceAsync(udid, cancellationToken).ConfigureAwait(false) != null
				? null : await IosDevices.GetTunnelAddressAsync(udid, cancellationToken).ConfigureAwait(false);
			var info = new ProcessStartInfo("/usr/bin/xcrun") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
			foreach (string argument in new[] { "devicectl", "device", "process", "launch", "--console", "--terminate-existing", "--device", udid, bundleId })
				info.ArgumentList.Add(argument);
			foreach (var variable in GetLaunchEnvironment(devicePort, Token, tunnelAddress))
				info.Environment[variable.Key] = variable.Value;
			launcher = new Process { StartInfo = info };
			void Received(object sender, DataReceivedEventArgs e)
			{
				if (string.IsNullOrEmpty(e.Data))
					return;
				lock (lastOutput) {
					if (lastOutput.Count == 20)
						lastOutput.RemoveAt(0);
					lastOutput.Add(e.Data.Trim());
				}
				output(e.Data);
			}
			launcher.OutputDataReceived += Received;
			launcher.ErrorDataReceived += Received;
			if (!launcher.Start())
				throw new InvalidOperationException("devicectl could not be started.");
			launcher.BeginOutputReadLine();
			launcher.BeginErrorReadLine();

			// The agent takes one connection, so the one that succeeds here is the one the debugger uses
			using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
				timeout.CancelAfter(StartTimeout);
				try {
					while (true) {
						if (launcher.HasExited)
							throw new InvalidOperationException("The app could not be started on the device: " + LastOutput());
						device = tunnelAddress == null ? await UsbMux.ConnectAsync(udid, devicePort, timeout.Token).ConfigureAwait(false)
							: await ConnectAsync(tunnelAddress, devicePort, timeout.Token).ConfigureAwait(false);
						if (device != null)
							break;
						await Task.Delay(200, timeout.Token).ConfigureAwait(false);
					}
				} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
					throw new TimeoutException("The debugger agent did not start in the app. " + LastOutput());
				}
			}
			listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start(1);
			HostPort = ((IPEndPoint)listener.LocalEndpoint).Port;
			ForwardAsync().ContinueWith(_ => { }, TaskScheduler.Default);
		}

		/// <summary>Null while nothing listens there.</summary>
		static async Task<Stream> ConnectAsync(IPAddress address, int port, CancellationToken cancellationToken)
		{
			var client = new TcpClient(address.AddressFamily) { NoDelay = true };
			try {
				await client.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
				return client.GetStream(); // closes the connection when it is disposed
			} catch (SocketException) {
				client.Dispose();
				return null;
			} catch {
				client.Dispose();
				throw;
			}
		}

		string LastOutput()
		{
			lock (lastOutput)
				return string.Join(" ", lastOutput);
		}

		/// <summary>Joins the debugger's connection to the device's until either ends.</summary>
		async Task ForwardAsync()
		{
			try {
				using var client = await listener.AcceptTcpClientAsync(ended.Token).ConfigureAwait(false);
				listener.Stop();
				client.NoDelay = true;
				await using var host = client.GetStream();
				await Task.WhenAny(host.CopyToAsync(device, ended.Token), device.CopyToAsync(host, ended.Token)).ConfigureAwait(false);
			} finally {
				await device.DisposeAsync().ConfigureAwait(false);
			}
		}

		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref disposed, 1) != 0)
				return;
			ended.Cancel();
			listener?.Stop();
			if (device != null)
				await device.DisposeAsync().ConfigureAwait(false);
			if (launcher == null)
				return;
			try {
				if (!launcher.HasExited) {
					// devicectl ends the app with itself when it is asked to; killed, it leaves the app running
					await IosSimulatorDebugSupport.RunAsync("/bin/kill", new[] { "-TERM", launcher.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }, CancellationToken.None).ConfigureAwait(false);
					using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
					try {
						await launcher.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
					} catch (OperationCanceledException) {
						launcher.Kill(true);
					}
				}
			} catch (InvalidOperationException) {
				// It ended by itself, or never started
			}
			launcher.Dispose();
		}
	}
}
