using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Starts a design host in a web worker (DesignHost/, FormsHost/). One host serves all documents of its kind.</summary>
/// <param name="kind">its name in designer.js</param>
sealed partial class DesignHostStarter(string kind, string hostAssembly) : IDesignerHostStarter
{
	/// <param name="roots">The folders that the host may see.</param>
	/// <param name="receive">Gets an object whose "data" is a message of the worker. The first, empty one says that the host listens.</param>
	/// <param name="ended">Gets the reason when the worker's .NET ended.</param>
	[JSImport("globalThis.shell.designer.start")]
	private static partial void StartWorker(string kind, string token, string[] roots, [JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> receive,
		[JSMarshalAs<JSType.Function<JSType.String>>] Action<string> ended);

	[JSImport("globalThis.shell.designer.post")]
	private static partial void Post(string kind, byte[] message, string[] roots);

	[JSImport("globalThis.shell.designer.stop")]
	private static partial void StopWorker(string kind);

	public bool CanStart(string path) => Path.GetFileName(path) == hostAssembly;

	public async Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
	{
		var listens = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var connection = new WorkerConnection(message => Post(kind, message, WorkFolders.OfDesigner()), () => StopWorker(kind));
		StartWorker(kind, start.Token, WorkFolders.OfDesigner(), e => {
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
