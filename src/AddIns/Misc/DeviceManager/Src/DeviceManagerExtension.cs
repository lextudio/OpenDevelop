// Device Manager, written against OpenDevelop.Extensibility. It runs in the IDE process: the dialog is a WPF window
// from Designer.Presentation, owned by the main window, and it shares DeviceService.Default with the designers.

using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AndroidDeviceManager;
using ICSharpCode.SharpDevelop.Designer.Devices;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.DeviceManager
{
	[Contribution]
	public sealed class DeviceManagerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.DeviceManager", new System.Version(1, 0), "OpenDevelop", "Device Manager",
				"One manager for every device the designers can target: iOS simulators (simctl), Android emulators (avdmanager) and this computer."),
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>Tools &gt; Device Manager: the shared manager for every device platform.</summary>
	[Contribution]
	public sealed class ShowDeviceManagerCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Devices.Menu.Title}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> System.Windows.Application.Current.Dispatcher.InvokeAsync(
				() => DeviceManagerWindow.Show(System.Windows.Application.Current.MainWindow)).Task;
	}

	/// <summary>
	/// At startup: reads the Android SDK location, and loads DeviceManager.dll so DevFlow discovers the od.devices.* actions
	/// without the Tools menu item being clicked first.
	/// </summary>
	[Contribution]
	public sealed class LoadDevFlowActionsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Device Manager DevFlow actions") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DeviceSdkSettings.InitializeAsync(Extensibility, cancellationToken);
	}

	/// <summary>Registers the Android provider at startup, so designers see AVDs without the Device Manager window ever being opened.</summary>
	[Contribution]
	public sealed class RegisterAndroidDeviceProviderCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Register the Android device provider") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			DeviceService.Default.Register(new AndroidDeviceProvider());
			return Task.CompletedTask;
		}
	}
}
