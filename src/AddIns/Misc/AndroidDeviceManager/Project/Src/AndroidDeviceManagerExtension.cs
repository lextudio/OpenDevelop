// Android Device Manager, written against OpenDevelop.Extensibility. It runs in the IDE process: it registers its
// provider with the IDE's DeviceService.Default, which the designers and the Device Manager share.

using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Designer.Devices;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.AndroidDeviceManager
{
	[Contribution]
	public sealed class AndroidDeviceManagerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AndroidDeviceManager", new System.Version(1, 0), "OpenDevelop", "Android Device Manager",
				"Android emulator support for the shared Device Manager: lists, starts, stops and deletes AVDs via the Android command-line tools, and hosts the AVD editor that creates and edits them."),
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>Registers the Android provider at startup, so designers see AVDs without the Device Manager window ever being opened.</summary>
	[Contribution]
	public sealed class RegisterDeviceProviderCommand : Command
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
