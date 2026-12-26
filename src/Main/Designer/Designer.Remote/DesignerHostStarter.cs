// How a designer host comes to life and is reached: the seam between the shared client
// (DesignerHostProcessClient) and the platform. The desktop starts a child process; a platform
// that cannot start programs supplies its own starter.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>Starts hosts. See <see cref="DesignerHostProcessClient.DefaultStarter"/>.</summary>
	public interface IDesignerHostStarter
	{
		/// <summary>Whether this starter has that host, so that a caller can say what is missing before it opens a document.</summary>
		/// <param name="hostAssembly">As <see cref="DesignerHostStart.HostAssembly"/>; not a full path where assemblies have no location.</param>
		bool CanStart(string hostAssembly);

		/// <summary>
		/// Starts the host and connects to it. Throws <see cref="DesignerHostExitedException"/> when the host ended before it
		/// connected and <see cref="TimeoutException"/> when it did not connect in time; in every failure, cancellation
		/// included, the host is gone when this throws.
		/// </summary>
		Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken);
	}

	/// <summary>A running host.</summary>
	public interface IDesignerHostConnection : IDisposable
	{
		/// <summary>The channel for the RPC messages, in both directions.</summary>
		Stream Stream { get; }

		/// <summary>The id the host must report in its handshake; null when the starter cannot know it. Stays the same after the end.</summary>
		int? ProcessId { get; }

		/// <summary>Whether the host has ended. May be true a moment before <see cref="Exited"/> completes.</summary>
		bool HasExited { get; }

		/// <summary>Completes when the host has ended, with its exit code or null when that is unknown. Never fails.</summary>
		Task<int?> Exited { get; }

		/// <summary>Ends the host and what it started. Does nothing when it has ended.</summary>
		void Kill();

		/// <summary>
		/// Whether the host runs in this process. It cannot be ended then, only cut off, and a new one starts from nothing on the same
		/// processor; so a call that would end it when it takes too long has no time limit.
		/// </summary>
		bool SharesProcess => false;

		/// <summary>The processor time the host has used so far; null when the starter cannot know it.</summary>
		TimeSpan? ProcessorTime => null;
	}

	/// <summary>A connection to a host that cannot read this process's files, such as one in a web worker.</summary>
	public interface IDesignerHostFiles
	{
		/// <summary>
		/// Gives the host the files that are new or have changed since the last call, and takes away the named ones that are gone.
		/// The host has them before any message that is sent afterwards.
		/// </summary>
		void Send(IReadOnlyCollection<string> fileNames);
	}

	/// <summary>The host ended before it connected.</summary>
	public sealed class DesignerHostExitedException : Exception
	{
		public DesignerHostExitedException(int? exitCode) : base("The host ended before it connected.") => ExitCode = exitCode;
		public int? ExitCode { get; }
	}

	/// <summary>What a starter needs to know. The members in the second half are for a child process only.</summary>
	public sealed class DesignerHostStart
	{
		public DesignerHostStart(string hostAssembly, string token, Action<string> output)
		{
			HostAssembly = hostAssembly;
			Token = token;
			Output = output;
		}

		/// <summary>Absolute path of the host's assembly, as deployed for the desktop.</summary>
		public string HostAssembly { get; }

		/// <summary>The secret that the host must be given and that the IDE sends in the handshake.</summary>
		public string Token { get; }

		/// <summary>Takes each line the host writes, from the start on and from any thread.</summary>
		public Action<string> Output { get; }

		/// <summary>The host's own arguments, without the port and the token.</summary>
		public IList<string> Arguments { get; } = new List<string>();

		/// <summary>Null: that of the IDE.</summary>
		public string? WorkingDirectory { get; set; }

		/// <summary>Variables to set in addition to the inherited ones.</summary>
		public IDictionary<string, string> Environment { get; } = new Dictionary<string, string>();

		public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(30);

		/// <summary>The program that runs the host.</summary>
		public string Program { get; set; } = "dotnet";

		/// <summary>The program's arguments for a port of the loopback interface.</summary>
		public Func<int, string> CommandLine { get; set; } = _ => "";

		/// <summary>Last changes to the process that is about to start.</summary>
		public Action<ProcessStartInfo>? Configure { get; set; }
	}
}
