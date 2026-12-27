using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Windows.Forms;
using ICSharpCode.FormsDesigner.Host;
using LibreWinForms.Platform;
using LibreWinForms.ProGPU;
using OpenDevelop.Launchers.Browser.WindowsForms;
using ProGPU.Backend;
using ProGPU.Browser;

namespace OpenDevelop.Launchers.Browser.FormsHost;

/// <summary>Runs the IDE's own Windows Forms design host in a web worker. Unlike on the desktop it has one thread, which waits for the GPU with
/// openavalon-dialogs.js when a picture is read back.</summary>
public static partial class Host
{
	[JSImport("globalThis.designHost.connect")]
	private static partial void Connect([JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> receive);

	[JSImport("globalThis.designHost.post")]
	private static partial void Post(byte[] message);

	/// <param name="run">is called in a task of its own after each <see cref="TakeTurn"/>, where it can wait</param>
	[JSImport("globalThis.designHost.takeTurns")]
	private static partial void TakeTurns([JSMarshalAs<JSType.Function>] Action run);

	[JSImport("globalThis.designHost.takeTurn")]
	private static partial void TakeTurn();

	/// <summary>OpenAvalon's own, as in ProgramLauncher.</summary>
	[DllImport("openavalon_wait", EntryPoint = "openavalon_wait_for_frame")]
	private static extern void WaitForFrame();

	/// <summary>DesignLauncher in Page/ calls it by name.</summary>
	public static async Task Run(string token, string[] fonts)
	{
		BrowserGpuCapabilities capabilities = await BrowserGpuRuntime.InitializeAsync(new() {
			ExecutionMode = BrowserExecutionMode.MainThread,
			GpuProfile = BrowserGpuProfile.Full,
		});
		if (!capabilities.IsSupported)
			throw new PlatformNotSupportedException(string.Join("; ", capabilities.Diagnostics));
		using BrowserGpuContext gpu = BrowserGpuContext.Create(capabilities);
		WgpuContext.YieldToPage = WaitForFrame;

		var turns = new HostTurns(TakeTurn, WaitForFrame);
		TakeTurns(turns.RunAll);
		RuntimeHelpers.RunModuleConstructor(typeof(FormsDesignerHost).Module.ModuleHandle);
		PagePlatform.TakePlaceOfDesktop();
		RegisterPlatform(turns);
		SynchronizationContext.SetSynchronizationContext(turns);
		Application.EnableVisualStyles();
		Application.SetCompatibleTextRenderingDefault(false);

		var port = new PortStream(Post);
		Task served = FormsDesignerHost.RunAsync(port, token, turns);
		Connect(e => {
			using (e)
				port.Receive(e.GetPropertyAsByteArray("data")!);
		});
		await served;
	}

	static void RegisterPlatform(HostTurns turns)
	{
		var handles = new ManagedLibreHandleRegistry();
		var windows = new HiddenWindows(handles);
		var painting = new HiddenPainting();
		var text = new ProGpuTextRendererService();
		var timers = new HostTimers(turns);
		var clipboard = new ProGpuClipboardService();
		LibrePlatform.Register(new LibrePlatformServices(
			turns,
			timers,
			handles,
			windows,
			windows,
			painting,
			UnsupportedLibreDesktopCaptureService.Instance,
			UnsupportedLibreNativeFontInteropService.Instance,
			UnsupportedLibreNativeGraphicsInteropService.Instance,
			new ProGpuVisualStyleService(),
			DefaultLibreSystemSettingsService.Instance,
			text,
			DefaultLibrePowerStatusService.Instance,
			new ProGpuMessageBoxService(turns, handles, windows, windows, painting, clipboard, DefaultLibreSystemSettingsService.Instance, timers),
			new ManagedLibreColorDialogService(turns, handles, windows, windows, painting, text),
			new ManagedLibreFontDialogService(turns, handles, windows, windows, painting, text, new ProGpuFontCatalog()),
			new NoFileDialogs(),
			new DefaultLibreInputLanguageService(CultureInfo.CurrentCulture),
			new NoDragDrop(),
			new ProGpuPopupSurfaceService(turns, windows, painting),
			clipboard));
	}
}
