using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Devices;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace Debugger.AddIn.Ios
{
	/// <summary>
	/// Debug &gt; iOS Device: which simulator or physical device F5 uses for the startup project, stored as its
	/// <see cref="IosSimulatorProjectBehavior.SimulatorPreferenceKey"/> preference. "Automatic" clears it, and
	/// the behavior then takes a booted iPhone, else the newest one.
	/// </summary>
	[Contribution]
	public sealed class IosSimulatorAnchor : DynamicCommandAnchor
	{
		/// <param name="Udid">The UDID to store, or null for "Automatic".</param>
		public sealed record Choice(string Label, string Udid, bool IsChecked);

		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("iOS devices") {
			Placements = [DebuggerExtension.IosSimulatorMenu],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			var project = SD.ProjectService.CurrentSolution?.StartupProject;
			if (project == null)
				return Array.Empty<DynamicMenuItem>();
			var devices = DeviceService.Default.Devices;
			IosDevices.RefreshAsync().FireAndForget();
			// The menu is built synchronously from the last device snapshot; an empty one is refreshed for next time
			if (!devices.Any(d => d.Platform == DevicePlatform.IosSimulator) && IosDevices.Known.Count == 0) {
				DeviceService.Default.RefreshAsync().FireAndForget();
				return new[] { new DynamicMenuCommand("${res:MainWindow.Windows.Debug.IosSimulator.Refreshing}", (_, _) => Task.CompletedTask) { IsEnabled = false } };
			}
			var preferred = project.Preferences.Get(IosSimulatorProjectBehavior.SimulatorPreferenceKey, string.Empty);
			return BuildChoices(devices, preferred, "${res:MainWindow.Windows.Debug.IosSimulator.Automatic}", IosDevices.Known)
				.Select(choice => new DynamicMenuCommand(choice.Label, (_, _) => SD.MainThread.InvokeAsync(() => Select(project, choice.Udid))) { IsChecked = choice.IsChecked })
				.ToArray();
		}

		/// <summary>Stores the simulator or device F5 uses for <paramref name="project"/>; null or empty means "Automatic".</summary>
		public static void Select(IProject project, string udid)
		{
			project.Preferences.Set(IosSimulatorProjectBehavior.SimulatorPreferenceKey, udid ?? string.Empty);
			project.SavePreferences();
		}

		/// <summary>"Automatic" first, then the physical devices, then each simulator by name and runtime; the stored one is checked, or
		/// "Automatic" when none is stored or the stored simulator no longer exists. A stored physical device is not replaced by "Automatic"
		/// when it is not known now, because F5 does not do that either: nothing is checked then.</summary>
		public static IReadOnlyList<Choice> BuildChoices(IEnumerable<Device> devices, string preferredUdid, string automaticLabel, IReadOnlyList<IosDevice> physicalDevices = null)
		{
			var simulators = devices.Where(d => d.Platform == DevicePlatform.IosSimulator)
				.OrderBy(d => d.Family)
				.ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
				.ThenByDescending(d => Version.TryParse(d.RuntimeVersion, out var version) ? version : new Version(0, 0))
				.ToList();
			var preferred = string.IsNullOrEmpty(preferredUdid)
				? null
				: simulators.FirstOrDefault(d => string.Equals(IosSimulatorProjectBehavior.SimctlUdid(d), preferredUdid, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(d.Id, preferredUdid, StringComparison.OrdinalIgnoreCase));
			var choices = new List<Choice> { new Choice(automaticLabel, null, preferred == null && !IosDevice.IsDeviceUdid(preferredUdid)) };
			foreach (var device in physicalDevices ?? []) {
				choices.Add(new Choice(device.Name + " (iOS " + device.OSVersion + ")" + (device.IsConnected ? " •" : string.Empty), device.Udid,
					string.Equals(device.Udid, preferredUdid, StringComparison.OrdinalIgnoreCase)));
			}
			foreach (var simulator in simulators) {
				var booted = simulator.State == DeviceState.Booted ? " •" : string.Empty;
				choices.Add(new Choice(simulator.Name + " (" + simulator.RuntimeLabel + ")" + booted,
					IosSimulatorProjectBehavior.SimctlUdid(simulator), ReferenceEquals(simulator, preferred)));
			}
			return choices;
		}
	}

	/// <summary>The startup project declares a net11.0-ios or later target framework, on macOS.</summary>
	public static class IosSimulatorStartupProjectCondition
	{
		public static bool IsValid() => IosSimulatorProjectCondition.IsValid(SD.ProjectService.CurrentSolution?.StartupProject);
	}
}
