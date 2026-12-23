using System.IO;
using System.Windows.Media;
using System.Windows.Media.ProGPU;
using ICSharpCode.WpfDesign.SurfaceHost;
using ProGPU.Backend.Dawn;
using ProGPU.Scene;
using Silk.NET.WebGPU;

namespace OpenDevelop.Launchers.Android.DesignHost;

/// <summary>Starts the IDE's own WPF design host in this process. Unlike on the desktop, the GPU device is an offscreen Dawn one, the fonts are
/// registered by file, and the process that the IDE knows is the `dotnet` program in front of this one.</summary>
public static class Host
{
	static DawnGpuContext? gpu;

	public static int Run(string[] arguments, string[] fonts) => WpfSurfaceHost.Run(arguments, new WpfSurfaceHostOptions {
		ProcessId = int.Parse(Environment.GetEnvironmentVariable("OD_DOTNET_PID")!),
		CreateRenderTarget = CreateRenderTarget,
		Prepare = () => {
			ProGpuWpfNativeMediaServices.Initialize();
			foreach (string font in fonts.Append("/system/fonts/NotoSansCJK-Regular.ttc").Where(File.Exists))
				ApplicationFonts.AddFile(font);
		},
	});

	static ProGpuWpfCompositionTarget CreateRenderTarget()
	{
		gpu ??= DawnGpuContext.CreateOffscreen(BackendType.Vulkan, false);
		return new ProGpuWpfCompositionTarget(gpu.Context, new Compositor(gpu.Context, TextureFormat.Rgba8Unorm), ownsContext: false, ownsCompositor: true);
	}
}
