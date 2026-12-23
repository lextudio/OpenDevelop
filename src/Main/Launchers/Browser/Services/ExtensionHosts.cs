using System.Reflection;
using Nerdbank.Streams;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;

namespace OpenDevelop.Launchers.Browser;

/// <summary>An extension's host in the page itself: the RPC of a host process, over streams in memory instead of a named pipe.</summary>
sealed class ExtensionHosts : IExtensionProcessStarter
{
	public bool CanStart => true;

	public Task<ExtensionProcessHost> StartAsync(Assembly extension, IExtensibilityHost host, CancellationToken cancellationToken)
	{
		var (ideEnd, hostEnd) = FullDuplexStream.CreatePair();
		_ = Run(hostEnd, extension);
		return Task.FromResult(ExtensionProcessHost.Connect(ideEnd, host));
	}

	static async Task Run(Stream stream, Assembly extension)
	{
		try {
			await ExtensionProcess.RunAsync(stream, extension);
		} catch (Exception e) {
			Console.WriteLine($"[extension] the host of {extension.GetName().Name} ended: {e}");
		}
	}
}
