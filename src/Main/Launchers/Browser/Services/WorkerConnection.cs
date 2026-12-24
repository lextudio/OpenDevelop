using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>A host that runs in a web worker.</summary>
sealed class WorkerConnection(Action<byte[]> post, Action stop) : IDesignerHostConnection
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
