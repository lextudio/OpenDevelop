using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// The part of the Microsoft.WSL.Containers SDK the add-in uses, as plain strings and our own records, so the runtime logic
	/// is testable without Windows. The real binding (a separate Windows-only assembly, <c>ContainerManager.WslcSdk</c>) implements it
	/// over one WSL session; containers are addressed by name or id, whoever created them.
	/// </summary>
	public interface IWslcSdk
	{
		/// <summary>The session containers live in; the CLI is pointed at the same one with <c>--session</c>.</summary>
		string SessionName { get; }
		string? Version { get; }
		/// <summary>Components WSL still needs before containers can run (empty when ready).</summary>
		IReadOnlyList<string> MissingComponents();
		Task StartAsync(string nameOrId, CancellationToken ct);
		Task StopAsync(string nameOrId, bool kill, CancellationToken ct);
		Task DeleteAsync(string nameOrId, CancellationToken ct);
		Task<string> InspectAsync(string nameOrId, CancellationToken ct);
		/// <summary>Creates and starts a container; returns its id.</summary>
		Task<string> RunAsync(RunOptions options, CancellationToken ct);
		Task PullImageAsync(string reference, CancellationToken ct);
		Task DeleteImageAsync(string nameOrId, CancellationToken ct);
		Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct);
	}
}
