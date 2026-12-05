using System.Threading;
using System.Threading.Tasks;

using System;
using System.Collections.Generic;

namespace ICSharpCode.ContainerManager
{
	public enum ContainerState
	{
		Unknown,
		Created,
		Running,
		Stopping,
		Stopped,
	}

	public sealed record PublishedPort(string HostAddress, int HostPort, int ContainerPort, string Protocol)
	{
		public override string ToString() => $"{HostAddress}:{HostPort}->{ContainerPort}/{Protocol}";
	}

	public sealed record ContainerInfo(
		string Id,
		string Image,
		ContainerState State,
		string? Address,
		IReadOnlyList<PublishedPort> Ports,
		int? Cpus,
		long? MemoryBytes);

	public sealed record ImageInfo(string Reference, string? Digest, long? SizeBytes);

	public sealed record RuntimeStatus(bool Available, bool ServiceRunning, string? Version, string Detail);

	/// <summary>A failed <c>container</c> invocation; <see cref="Message"/> carries its stderr.</summary>
	public sealed class ContainerOperationException : Exception
	{
		public ContainerOperationException(string message) : base(message) { }
	}

	public sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError)
	{
		public bool Succeeded => ExitCode == 0;
	}

	/// <summary>Spawns a process with an explicit argument list; never a shell string.</summary>
	public interface ICommandRunner
	{
		System.Threading.Tasks.Task<CommandResult> RunAsync(
			string executable, IReadOnlyList<string> arguments, System.Threading.CancellationToken cancellationToken = default);
	}

	public interface IContainerRuntime
	{
		Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default);
		Task StartSystemAsync(CancellationToken ct = default);
		Task StopSystemAsync(CancellationToken ct = default);
		Task<IReadOnlyList<ContainerInfo>> ListContainersAsync(CancellationToken ct = default);
		Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct = default);
		Task StartAsync(string id, CancellationToken ct = default);
		Task StopAsync(string id, CancellationToken ct = default);
		Task KillAsync(string id, CancellationToken ct = default);
		Task DeleteAsync(string id, CancellationToken ct = default);
		Task<string> InspectAsync(string id, CancellationToken ct = default);
		Task PullImageAsync(string reference, CancellationToken ct = default);
		Task DeleteImageAsync(string reference, CancellationToken ct = default);
		/// <summary>Runs a detached container and returns the id the CLI printed.</summary>
		Task<string> RunAsync(RunOptions options, CancellationToken ct = default);
		Task<string> BuildAsync(BuildOptions options, CancellationToken ct = default);

		/// <summary>The executable plus arguments for an interactive command (shell, follow logs), for the Terminal pad.</summary>
		/// <summary>The CLI's name as the user types it ("container", "wslc"), for showing command lines.</summary>
		string CliName { get; }
		/// <summary>The exact arguments <see cref="RunAsync"/> will pass, for the New Container preview.</summary>
		IReadOnlyList<string> RunArguments(RunOptions options);

		TerminalCommand ShellCommand(string id, string shell = "sh");
		TerminalCommand LogsCommand(string id);
	}

	public sealed record TerminalCommand(string Executable, IReadOnlyList<string> Arguments);

	public sealed record BuildOptions(string ContextDirectory, string Tag, string? File = null)
	{
		public IReadOnlyList<string> ToArguments()
		{
			var args = new List<string> { "build", "-t", Tag };
			if (!string.IsNullOrWhiteSpace(File)) {
				args.Add("-f");
				args.Add(File!);
			}
			args.Add(ContextDirectory);
			return args;
		}
	}

	public sealed record RunOptions
	{
		public string Image { get; init; } = "";
		public string? Name { get; init; }
		/// <summary>"host:container" or "host:container/proto" entries.</summary>
		public IReadOnlyList<string> Ports { get; init; } = Array.Empty<string>();
		/// <summary>"KEY=value" entries.</summary>
		public IReadOnlyList<string> Environment { get; init; } = Array.Empty<string>();
		/// <summary>"hostPath:containerPath" entries.</summary>
		public IReadOnlyList<string> Volumes { get; init; } = Array.Empty<string>();
		public int? Cpus { get; init; }
		/// <summary>Memory with unit suffix as the CLI accepts it, for example "1G" or "512M".</summary>
		public string? Memory { get; init; }
		public IReadOnlyList<string> Command { get; init; } = Array.Empty<string>();

		/// <summary>The one place the Run form becomes arguments; the pad shows this exact list before running it.</summary>
		/// <param name="cpusFlag">The CLI's flag for the CPU count: Apple's tool takes <c>-c</c>, wslc takes <c>--cpus</c>.</param>
		public IReadOnlyList<string> ToArguments(string cpusFlag = "-c")
		{
			if (string.IsNullOrWhiteSpace(Image))
				throw new ContainerOperationException("An image is required.");
			var args = new List<string> { "run", "-d" };
			if (!string.IsNullOrWhiteSpace(Name)) { args.Add("--name"); args.Add(Name!); }
			foreach (var p in Ports) { args.Add("-p"); args.Add(p); }
			foreach (var e in Environment) { args.Add("-e"); args.Add(e); }
			foreach (var v in Volumes) { args.Add("-v"); args.Add(v); }
			if (Cpus is > 0) { args.Add(cpusFlag); args.Add(Cpus.Value.ToString()); }
			if (!string.IsNullOrWhiteSpace(Memory)) { args.Add("-m"); args.Add(Memory!); }
			args.Add(Image);
			args.AddRange(Command);
			return args;
		}
	}
}
