// Android SDK Manager, written against OpenDevelop.Extensibility. It runs in the IDE process: its window is a WPF
// window owned by the main window.

using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.AndroidSdkManager
{
	[Contribution]
	public sealed class AndroidSdkManagerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AndroidSdkManager", new System.Version(1, 0), "OpenDevelop", "Android SDK Manager",
				"Standalone tool window for viewing, installing and removing Android SDK platforms, tools and system images via the Android command-line sdkmanager."),
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>Tools &gt; Android SDK Manager.</summary>
	[Contribution]
	public sealed class ShowAndroidSdkManagerCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AndroidSdkManager.Menu.Title}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> System.Windows.Application.Current.Dispatcher.InvokeAsync(
				() => new AndroidSdkManagerWindow { Owner = System.Windows.Application.Current.MainWindow }.Show()).Task;
	}

	/// <summary>
	/// At startup: reads the SDK Manager's settings, and loads AndroidSdkManager.dll so DevFlow discovers the od.androidsdk.*
	/// actions without the Tools menu item being clicked first.
	/// </summary>
	[Contribution]
	public sealed class LoadDevFlowActionsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Android SDK Manager DevFlow actions") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> AndroidSdkSettings.InitializeAsync(Extensibility, cancellationToken);
	}
}
