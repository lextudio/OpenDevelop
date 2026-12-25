using System.IO;
using System.Runtime.Loader;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Nerdbank.Streams;

namespace OpenDevelop.Launchers.Ide;

/// <summary>Runs the C# host in this process and gives the IDE a stream to it. Every other host is a program for the IDE.</summary>
sealed class HostStarter(string ide, Action<string> log) : IDesignerHostStarter
{
	const string RoslynHost = "ICSharpCode.Roslyn.Host.dll";

	static bool IsRoslyn(string hostAssembly) => Path.GetFileName(hostAssembly) == RoslynHost;

	public bool CanStart(string hostAssembly) => IsRoslyn(hostAssembly) || ProcessDesignerHostStarter.Instance.CanStart(hostAssembly);

	public Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
	{
		if (!IsRoslyn(start.HostAssembly))
			return ProcessDesignerHostStarter.Instance.StartAsync(start, cancellationToken);
		var (near, far) = FullDuplexStream.CreatePair();
		// On another thread: the host's own start takes a while, and the UI thread may be the caller.
		var running = Task.Run(() => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(ide, "RoslynHost", RoslynHost))
			.GetType("ICSharpCode.SharpDevelop.LanguageServices.Host.Program", throwOnError: true)!
			.GetMethod("RunAsync")!.CreateDelegate<Func<Stream, Task>>()(far));
		running.ContinueWith(ended => {
			log("C# service ended: " + ended.Exception);
			near.Dispose();
		}, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
		return Task.FromResult<IDesignerHostConnection>(new Connection(near, running));
	}

	sealed class Connection(Stream stream, Task running) : IDesignerHostConnection
	{
		public Stream Stream => stream;
		public int? ProcessId => null;
		public bool SharesProcess => true;
		public bool HasExited => running.IsCompleted;
		public Task<int?> Exited { get; } = running.ContinueWith(_ => (int?)null, TaskScheduler.Default);
		public void Kill() => stream.Dispose();
		public void Dispose() => stream.Dispose();
	}
}
