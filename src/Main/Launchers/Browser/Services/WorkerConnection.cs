using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>A host that runs in a web worker.</summary>
class WorkerConnection(Action<byte[]> post, Action stop) : IDesignerHostConnection
{
	readonly TaskCompletionSource<int?> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public PortStream Port { get; } = new(post);
	public Stream Stream => Port;
	public int? ProcessId => null;
	public bool HasExited => exited.Task.IsCompleted;
	public Task<int?> Exited => exited.Task;

	public void Kill()
	{
		if (!exited.TrySetResult(null))
			return;
		stop();
		Port.End();
	}

	public void Dispose() => Kill();
}

/// <summary>A host that gets the files it reads by their names.</summary>
sealed class WorkerConnectionWithFiles(Action<byte[]> post, Action<string[]> sendFiles, Action stop) : WorkerConnection(post, stop), IDesignerHostFiles
{
	public void Send(IReadOnlyCollection<string> fileNames)
	{
		if (!HasExited)
			sendFiles([.. fileNames]);
	}
}
