using System;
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
		dispatcher.Dispatch(() => {
			options.Prepare?.Invoke();
			// As in Program: registers the "pack" addresses.
			return Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
		});
		return DesignerChildHost.Run(args, "WpfDesign.SurfaceHost",
			token => new MultiDocumentWpfSurfaceHostService(token, dispatcher) { ProcessId = options.ProcessId, CreateRenderTarget = options.CreateRenderTarget },
			afterShutdown: dispatcher.Shutdown);
	}
}
