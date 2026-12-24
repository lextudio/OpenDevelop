using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Starts the WPF design host in a web worker (DesignHost/). One host serves all documents.</summary>
sealed partial class DesignHostStarter : IDesignerHostStarter
{
	/// <param name="roots">The folders that the host may see.</param>
	/// <param name="receive">Gets an object whose "data" is a message of the worker. The first, empty one says that the host listens.</param>
	/// <param name="ended">Gets the reason when the worker's .NET ended.</param>
	[JSImport("globalThis.shell.designer.start")]
	private static partial void StartWorker(string token, string[] roots, [JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> receive,
		[JSMarshalAs<JSType.Function<JSType.String>>] Action<string> ended);

	[JSImport("globalThis.shell.designer.post")]
	private static partial void Post(byte[] message, string[] roots);

	[JSImport("globalThis.shell.designer.stop")]
	private static partial void StopWorker();

	public bool CanStart(string hostAssembly) => Path.GetFileName(hostAssembly) == "WpfDesign.SurfaceHost.dll";

	public async Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
	{
		var listens = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var connection = new WorkerConnection(message => Post(message, WorkFolders.OfDesigner()), StopWorker);
		StartWorker(start.Token, WorkFolders.OfDesigner(), e => {
			using (e) {
				byte[] message = e.GetPropertyAsByteArray("data")!;
				if (message.Length == 0)
					listens.TrySetResult();
				else
					connection.Port.Receive(message);
			}
		}, reason => {
			start.Output("The design host ended: " + reason);
			listens.TrySetException(new DesignerHostExitedException(null));
			connection.Kill();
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
