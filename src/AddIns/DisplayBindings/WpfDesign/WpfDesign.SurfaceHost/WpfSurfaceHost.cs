using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.ProGPU;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WpfDesign.SurfaceHost;

/// <summary>What <see cref="WpfSurfaceHost.Run"/> needs from a platform that runs this host in a process of its own making.</summary>
public sealed class WpfSurfaceHostOptions
{
	/// <summary>The id that the IDE expects in the handshake: that of the program it started, which may only pass everything on to
	/// this process.</summary>
	public int ProcessId { get; init; } = Environment.ProcessId;

	/// <summary>Makes the GPU target that a document is drawn with. Called on the WPF thread; the host never disposes the target.
	/// Null: a headless one with a device of the desktop's kind.</summary>
	public Func<ProGpuWpfCompositionTarget>? CreateRenderTarget { get; init; }

	/// <summary>Draws what the target has recorded in the given size and returns the pixels (RGBA, no padding), for a platform where the host
	/// cannot wait for the GPU. Null: the host draws to a texture and reads that.</summary>
	public Func<ProGpuWpfCompositionTarget, int, int, byte[]>? DrawFrame { get; init; }

	/// <summary>The names of the runtime's own assemblies, where it cannot load another assembly of the same name: a runtime with code that was
	/// compiled ahead of time ends the process then. The designer uses these in place of the project's copies. Null: no such rule.</summary>
	public IReadOnlySet<string>? RuntimeAssemblies { get; init; }

	/// <summary>Runs on the WPF thread before the first WPF object is made, for example to register fonts.</summary>
	public Action? Prepare { get; init; }
}

/// <summary>The host for a platform that cannot start it as a program: it is loaded into a process that exists already, and WPF gets a
/// thread of its own there. The desktop uses <see cref="Program"/>.</summary>
public static class WpfSurfaceHost
{
	/// <summary>Serves the IDE until it goes away, and returns the exit code.</summary>
	/// <param name="args">The arguments of the program: the port and the token.</param>
	public static int Run(string[] args, WpfSurfaceHostOptions options)
	{
		var dispatcher = new WpfHeadlessDispatcher();
		dispatcher.Dispatch(() => Prepare(options));
		return DesignerChildHost.Run(args, "WpfDesign.SurfaceHost", token => CreateService(token, dispatcher, options), afterShutdown: dispatcher.Shutdown);
	}

	/// <summary>Serves the IDE at the other end of the stream until it goes away. For a platform with one thread, which becomes the WPF
	/// thread: nothing here waits.</summary>
	public static Task RunAsync(Stream stream, string token, WpfSurfaceHostOptions options)
	{
		var dispatcher = new WpfHeadlessDispatcher(useCurrentThread: true);
		Prepare(options);
		return DesignerChildHost.RunAsync(stream, CreateService(token, dispatcher, options));
	}

	static Application Prepare(WpfSurfaceHostOptions options)
	{
		options.Prepare?.Invoke();
		// As in Program: registers the "pack" addresses.
		return Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
	}

	static MultiDocumentWpfSurfaceHostService CreateService(string token, WpfHeadlessDispatcher dispatcher, WpfSurfaceHostOptions options)
		=> new(token, dispatcher) {
			ProcessId = options.ProcessId, CreateRenderTarget = options.CreateRenderTarget, DrawFrame = options.DrawFrame,
			RuntimeAssemblies = options.RuntimeAssemblies,
		};
}
