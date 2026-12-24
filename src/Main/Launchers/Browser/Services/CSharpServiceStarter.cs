using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Starts the C# service in a web worker (CSharp/).</summary>
sealed partial class CSharpServiceStarter : IDesignerHostStarter
{
	/// <param name="receive">Gets an object whose "data" is a message of the worker. The first, empty one says that the service listens.</param>
	[JSImport("globalThis.shell.roslyn.start")]
	private static partial void StartWorker([JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> receive);

	[JSImport("globalThis.shell.roslyn.post")]
	private static partial void Post(byte[] message);

	/// <summary>The worker has a file system of its own.</summary>
	[JSImport("globalThis.shell.roslyn.sendFiles")]
	private static partial void SendFiles(string[] fileNames);

	[JSImport("globalThis.shell.roslyn.stop")]
	private static partial void StopWorker();

	public bool CanStart(string hostAssembly) => Path.GetFileName(hostAssembly) == "ICSharpCode.Roslyn.Host.dll";

	public async Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
	{
		var listens = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var connection = new WorkerConnectionWithFiles(Post, SendFiles, StopWorker);
		StartWorker(e => {
			using (e) {
				byte[] message = e.GetPropertyAsByteArray("data")!;
				if (message.Length == 0)
					listens.TrySetResult();
				else
					connection.Port.Receive(message);
			}
		});
		try {
			await listens.Task.WaitAsync(start.ConnectTimeout, cancellationToken);
			return connection;
		} catch {
			connection.Kill();
			throw;
		}
	}
}
