using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Debugger.AddIn.Ios
{
	/// <summary>A physical iPhone or iPad that is paired with this Mac.</summary>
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
					Text(properties, "software", "osVersionNumber", "stringValue") ?? string.Empty, Text(properties, "connection", "state") == "connected"));
			}
			return devices.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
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

		static async Task<IReadOnlyList<IosDevice>> AskAsync()
		{
			string file = Path.Combine(Path.GetTempPath(), "opendevelop-ios-devices-" + Guid.NewGuid().ToString("N") + ".json");
			try {
				await IosSimulatorDebugSupport.RunAsync("/usr/bin/xcrun", new[] { "devicectl", "list", "devices", "--quiet", "--timeout", "15", "--json-output", file }, CancellationToken.None).ConfigureAwait(false);
				var devices = IosDevice.Parse(await File.ReadAllTextAsync(file).ConfigureAwait(false));
				bool changed = !devices.SequenceEqual(Known);
				Known = devices;
				if (changed)
					Changed?.Invoke(null, EventArgs.Empty);
			} catch (Exception ex) {
				ICSharpCode.Core.LoggingService.Info("iOS devices are not available: " + ex.Message);
			} finally {
				try { File.Delete(file); } catch (IOException) { }
			}
			return Known;
		}
	}
}
