// The extension point for how the IDE starts a contributed designer's host process: what must be on the machine first,
// and the child's environment (a native toolkit's library paths, say). The generic host client starts the process;
// the launcher an extension declares (Designer.HostLauncher) only prepares and describes it.

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>An extension's preparation of its design host's process. One instance serves every host of the designer.</summary>
public abstract class DesignerHostLauncher
{
	/// <summary>Runs before each host process starts. Throw (with what to install, say) when the host cannot run here.</summary>
	public virtual void Prepare(string hostDll) { }

	/// <summary>
	/// Runs before each host process starts and returns the host to start: <paramref name="hostPath"/>, or another one, such
	/// as a native host that is built on this machine first: its absolute path and whole file name, on Windows with <c>.exe</c>.
	/// Each start includes the one after a crash, so return at once what is built already and up to date. The design view shows that it is loading meanwhile, so long work
	/// belongs here and not in <see cref="Prepare"/>, which this calls. It may start on the main thread. Throw as there.
	/// </summary>
	public virtual Task<string> PrepareAsync(string hostPath, CancellationToken cancellationToken)
	{
		Prepare(hostPath);
		return Task.FromResult(hostPath);
	}

	/// <summary>Adjusts the child process: environment variables, typically. The IDE's own environment is not changed.</summary>
	public virtual void ConfigureProcess(ProcessStartInfo startInfo) { }

	/// <summary>Explains a failed start (a missing native runtime, say); null keeps the original error.</summary>
	public virtual Exception? DescribeStartFailure(Exception exception) => null;
}
