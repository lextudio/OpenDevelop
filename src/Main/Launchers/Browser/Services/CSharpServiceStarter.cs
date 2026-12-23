using System.ComponentModel;
using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Starts the one host that the page has: the C# service, in a web worker (CSharp/). The designers' hosts do not run in a page.</summary>
sealed partial class CSharpServiceStarter : IDesignerHostStarter
{
	/// <param name="receive">Gets an object whose "data" is a message of the worker. The first, empty one says that the service listens.</param>
	[JSImport("globalThis.shell.roslyn.start")]
	private static partial void StartWorker([JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> receive);

	[JSImport("globalThis.shell.roslyn.post")]
	private static partial void Post(byte[] message);

	[JSImport("globalThis.shell.roslyn.stop")]
	private static partial void StopWorker();

	public bool CanStart(string hostAssembly) => Path.GetFileName(hostAssembly) == "ICSharpCode.Roslyn.Host.dll";

	public async Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
	{
		if (!CanStart(start.HostAssembly))
			throw new Win32Exception(2, $"A web page cannot start '{Path.GetFileName(start.HostAssembly)}'.");
		var listens = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var connection = new Connection();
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

	sealed class Connection : IDesignerHostConnection
	{
		readonly TaskCompletionSource<int?> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public PortStream Port { get; } = new(Post);
		public Stream Stream => Port;
		public int? ProcessId => null;
		public bool HasExited => exited.Task.IsCompleted;
		public Task<int?> Exited => exited.Task;

		public void Kill()
		{
			if (!exited.TrySetResult(null))
				return;
			StopWorker();
			Port.End();
		}

		public void Dispose() => Kill();
	}
}
