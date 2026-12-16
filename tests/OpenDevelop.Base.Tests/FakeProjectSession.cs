using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Base.Tests;

/// <summary>A host's project session whose program the test plays; stopping it ends it with 143.</summary>
sealed class FakeProjectSession(Action<ProjectSessionEvent> sink) : IProjectSessionHandle
{
	public const int Id = 4711;
	public int Stops;
	public Action<ProjectSessionEvent> Sink => sink;
	public int ProcessId => Id;
	public bool HasExited { get; private set; }

	public Task StopAsync(CancellationToken cancellationToken)
	{
		Interlocked.Increment(ref Stops);
		HasExited = true;
		sink(new ProjectSessionEvent(null, false, true, 143));
		return Task.CompletedTask;
	}
}
