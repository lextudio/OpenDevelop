using System.IO.Compression;
using System.Runtime.InteropServices.JavaScript;
using OpenDevelop.Launchers.Browser;
using RoslynHost = ICSharpCode.SharpDevelop.LanguageServices.Host.Program;

/// <summary>The C# and VB service in a web worker: Roslyn.Host's own program, with the worker's port in place of a connection.</summary>
static partial class Worker
{
	static readonly PortStream port = new(Post);

	[JSImport("post", "worker")]
	private static partial void Post(byte[] message);

	[JSExport]
	internal static void Receive(byte[] message) => port.Receive(message);

	static async Task Main()
	{
		// The runtime's assemblies are no files here, so the service looks for reference assemblies where an SDK has them.
		ZipFile.ExtractToDirectory("/reference.zip", $"/dotnet/packs/Microsoft.NETCore.App.Ref/{Environment.Version}/ref/net{Environment.Version.Major}.0");
		File.Delete("/reference.zip");
		Environment.SetEnvironmentVariable("DOTNET_ROOT", "/dotnet");
		Task served = RoslynHost.RunAsync(port);
		Post([]); // It listens: the page may send.
		await served;
	}
}
