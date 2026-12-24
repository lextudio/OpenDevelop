using System.Runtime.InteropServices.JavaScript;
using System.Windows.Media;
using System.Windows.Media.ProGPU;
using ICSharpCode.WpfDesign.SurfaceHost;
using ProGPU.Backend;
using ProGPU.Browser;
using ProGPU.Scene;
using Silk.NET.WebGPU;

namespace OpenDevelop.Launchers.Browser.DesignHost;

/// <summary>Runs the IDE's own WPF design host in a web worker. Unlike on the desktop it has one thread, which cannot wait for the GPU: a frame
/// is drawn on the worker's canvas, which a script can read at once.</summary>
public static unsafe partial class Host
{
	static BrowserGpuContext? gpu;

	[JSImport("globalThis.designHost.connect")]
	private static partial void Connect([JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> receive);

	[JSImport("globalThis.designHost.post")]
	private static partial void Post(byte[] message);

	[JSImport("globalThis.designHost.beginFrame")]
	private static partial void BeginFrame(int width, int height);

	/// <summary>The pixels of the canvas, as RGBA.</summary>
	[JSImport("globalThis.designHost.endFrame")]
	private static partial byte[] EndFrame();

	/// <summary>The names of the assemblies that the page's runtime has itself.</summary>
	[JSImport("globalThis.designHost.assemblies")]
	private static partial string[] RuntimeAssemblies();

	/// <summary>DesignLauncher in Page/ calls it by name.</summary>
	public static async Task Run(string token, string[] fonts)
	{
		BrowserGpuCapabilities capabilities = await BrowserGpuRuntime.InitializeAsync(new() {
			ExecutionMode = BrowserExecutionMode.MainThread,
			GpuProfile = BrowserGpuProfile.Full,
		});
		if (!capabilities.IsSupported)
			throw new PlatformNotSupportedException(string.Join("; ", capabilities.Diagnostics));
		gpu = BrowserGpuContext.Create(capabilities);

		var port = new PortStream(Post);
		Task served = WpfSurfaceHost.RunAsync(port, token, new WpfSurfaceHostOptions {
			// The IDE knows no process either, see DesignHostStarter in Services/.
			ProcessId = Environment.ProcessId,
			CreateRenderTarget = CreateRenderTarget,
			DrawFrame = DrawFrame,
			RuntimeAssemblies = RuntimeAssemblies().ToHashSet(StringComparer.OrdinalIgnoreCase),
			Prepare = () => {
				ProGpuWpfNativeMediaServices.Initialize();
				foreach (string font in fonts)
					ApplicationFonts.AddFile(font);
			},
		});
		Connect(e => {
			using (e)
				port.Receive(e.GetPropertyAsByteArray("data")!);
		});
		await served;
	}

	static ProGpuWpfCompositionTarget CreateRenderTarget()
	{
		WgpuContext context = gpu!.Context;
		return new ProGpuWpfCompositionTarget(context, new Compositor(context, context.SwapChainFormat), ownsContext: false, ownsCompositor: true);
	}

	static byte[] DrawFrame(ProGpuWpfCompositionTarget target, int width, int height)
	{
		WgpuContext context = gpu!.Context;
		BeginFrame(width, height);
		context.TryReconfigureIfNeeded((uint)width, (uint)height);
		var surface = new SurfaceTexture();
		context.Api.SurfaceGetCurrentTexture(context.Surface, &surface);
		if (surface.Status != SurfaceGetCurrentTextureStatus.Success)
			throw new InvalidOperationException("The canvas has no texture: " + surface.Status);
		var descriptor = new TextureViewDescriptor {
			Format = context.SwapChainFormat, Dimension = TextureViewDimension.Dimension2D, MipLevelCount = 1, ArrayLayerCount = 1, Aspect = TextureAspect.All,
		};
		TextureView* view = context.Api.TextureCreateView(surface.Texture, &descriptor);
		try {
			target.Render((uint)width, (uint)height, (uint)width, (uint)height, 1, view);
			context.Api.SurfacePresent(context.Surface);
			return EndFrame();
		} finally {
			context.Api.TextureViewRelease(view);
			context.Api.TextureRelease(surface.Texture);
		}
	}
}
