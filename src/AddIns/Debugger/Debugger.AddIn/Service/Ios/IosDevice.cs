using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Debugger.AddIn.Ios
{
	/// <summary>A physical iPhone or iPad that is paired with this Mac.</summary>
	/// <param name="IsConnected">Whether it is on a cable or in the same network, where devicectl connects to it on demand.</param>
	public sealed record IosDevice(string Udid, string Name, string OSVersion, bool IsConnected)
	{
		/// <summary>
		/// Whether an identifier is a physical device's rather than a simulator's: a simulator has a GUID, and a device 40 hexadecimal digits or
		/// eight, a dash and sixteen.
		/// </summary>
		public static bool IsDeviceUdid(string udid) =>
			Regex.IsMatch(udid ?? string.Empty, "^([0-9a-f]{40}|[0-9a-f]{8}-[0-9a-f]{16})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>The physical iOS and iPadOS devices in what <c>devicectl list devices --json-output</c> wrote.</summary>
		public static IReadOnlyList<IosDevice> Parse(string json)
		{
			var devices = new List<IosDevice>();
			using var document = JsonDocument.Parse(json);
			if (Find(document.RootElement, "result", "devices") is not { ValueKind: JsonValueKind.Array } list)
				return devices;
			foreach (var item in list.EnumerateArray()) {
				if (Find(item, "properties") is not { } properties || Text(properties, "hardware", "reality") != "physical"
					|| Text(properties, "hardware", "platform") is not ("iOS" or "iPadOS"))
					continue;
				string udid = Text(properties, "hardware", "udid");
				if (string.IsNullOrEmpty(udid) || Text(properties, "connection", "pairingState") != "paired")
					continue;
				devices.Add(new IosDevice(udid, Text(properties, "state", "name") ?? Text(properties, "hardware", "marketingName") ?? udid,
					Text(properties, "software", "osVersionNumber", "stringValue") ?? string.Empty, IsReachable(properties)));
			}
			return devices.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
		}

		// Over Wi-Fi the state is "disconnected" whenever no command has used the device for some seconds
		static bool IsReachable(JsonElement properties) => Text(properties, "connection", "state") switch {
			"connected" => true,
			"disconnected" => Text(properties, "connection", "transportType") is "wired" or "localNetwork",
			_ => false
		};

		/// <summary>The device's address in the tunnel to this Mac, in what <c>devicectl device info details --json-output</c> wrote.</summary>
		public static IPAddress ParseTunnelAddress(string json)
		{
			using var document = JsonDocument.Parse(json);
			return Find(document.RootElement, "result") is { } result
				&& IPAddress.TryParse(Text(result, "properties", "connection", "tunnelIPAddressString") ?? Text(result, "connectionProperties", "tunnelIPAddress"), out var address)
				&& address.IsIPv6UniqueLocal ? address : null;
		}

		static JsonElement? Find(JsonElement element, params string[] path)
		{
			foreach (string name in path) {
				if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
					return null;
			}
			return element;
		}

		static string Text(JsonElement element, params string[] path) =>
			Find(element, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
	}

	/// <summary>The physical devices this Mac knew when it was last asked.</summary>
	public static class IosDevices
	{
		static readonly object gate = new();
		static Task<IReadOnlyList<IosDevice>> running;

		public static IReadOnlyList<IosDevice> Known { get; private set; } = Array.Empty<IosDevice>();

		public static event EventHandler Changed;

		/// <summary>Asks again, or waits for the answer when that is being done already. Without Xcode there are no devices.</summary>
		public static Task<IReadOnlyList<IosDevice>> RefreshAsync(CancellationToken cancellationToken = default)
		{
			if (!OperatingSystem.IsMacOS())
				return Task.FromResult(Known);
			lock (gate) {
				if (running is not { IsCompleted: false })
					running = Task.Run(AskAsync);
				return running.WaitAsync(cancellationToken);
			}
		}

		/// <summary>
		/// Connects to the device when that has not been done yet, and returns its address in the encrypted tunnel to this Mac. The tunnel closes
		/// some seconds after its last use, and the next one has another address.
		/// </summary>
		public static async Task<IPAddress> GetTunnelAddressAsync(string udid, CancellationToken cancellationToken) =>
			IosDevice.ParseTunnelAddress(await DeviceCtlJsonAsync(cancellationToken, "device", "info", "details", "--device", udid).ConfigureAwait(false))
				?? throw new InvalidOperationException("The device cannot be reached over the network for debugging. Connect it with a USB cable.");

		/// <summary>Runs devicectl, which writes its JSON to a file only.</summary>
		static async Task<string> DeviceCtlJsonAsync(CancellationToken cancellationToken, params string[] arguments)
		{
			string file = Path.Combine(Path.GetTempPath(), "opendevelop-ios-devices-" + Guid.NewGuid().ToString("N") + ".json");
			try {
				await IosSimulatorDebugSupport.RunAsync("/usr/bin/xcrun", arguments.Prepend("devicectl").Concat(new[] { "--quiet", "--timeout", "15", "--json-output", file }).ToArray(), cancellationToken).ConfigureAwait(false);
				return await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
			} finally {
				try { File.Delete(file); } catch (IOException) { }
			}
		}

		static async Task<IReadOnlyList<IosDevice>> AskAsync()
		{
			try {
				var devices = IosDevice.Parse(await DeviceCtlJsonAsync(CancellationToken.None, "list", "devices").ConfigureAwait(false));
				bool changed = !devices.SequenceEqual(Known);
				Known = devices;
				if (changed)
					Changed?.Invoke(null, EventArgs.Empty);
			} catch (Exception ex) {
				ICSharpCode.Core.LoggingService.Info("iOS devices are not available: " + ex.Message);
			}
			return Known;
		}
	}
}
