using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// Everything the Docker-style CLIs have in common (Apple's <c>container</c>, Windows' <c>wslc</c>): locate the tool, run one
	/// command, map each operation to its command line. A backend overrides only what differs: command prefixes, a few verbs
	/// and flags, the JSON parsers, and how the service is probed, started and stopped.
	/// </summary>
	public abstract class CliContainerRuntime : IContainerRuntime
	{
		readonly Func<string?> locate;
		protected ICommandRunner Runner { get; }

		protected CliContainerRuntime(Func<string?> locate, ICommandRunner runner)
		{
			this.locate = locate;
			Runner = runner;
		}

		// ---- what a backend provides -------------------------------------------------------------------------

		public abstract string CliName { get; }
		protected abstract string NotFoundMessage { get; }
		protected abstract IReadOnlyList<ContainerInfo> ParseContainers(string json);
		protected abstract IReadOnlyList<ImageInfo> ParseImages(string json);
		public abstract Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default);
		public abstract Task StartSystemAsync(CancellationToken ct = default);
		public abstract Task StopSystemAsync(CancellationToken ct = default);

		/// <summary>Words before a container verb: none for Apple (<c>container stop x</c>), <c>container</c> for wslc.</summary>
		protected virtual string[] ContainerPrefix => Array.Empty<string>();
		/// <summary>Words before the build verb: none for Apple (<c>container build</c>), <c>image</c> for wslc.</summary>
		protected virtual string[] BuildPrefix => Array.Empty<string>();
		protected virtual string DeleteContainerVerb => "delete";
		protected virtual string DeleteImageVerb => "delete";
		protected virtual string FollowFlag => "-f";
		protected virtual string CpusFlag => "-c";

		// ---- shared plumbing ---------------------------------------------------------------------------------

		protected string? LocatedExecutable => locate();

		protected string Executable => locate() ?? throw new ContainerOperationException(NotFoundMessage);

		/// <summary>An id or reference must never be read by the CLI as a flag.</summary>
		protected static string Operand(string value)
		{
			if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
				throw new ContainerOperationException($"'{value}' is not a valid container or image name.");
			return value;
		}

		/// <summary>Options every command takes right after its verb, such as <c>--session name</c> for wslc.</summary>
		protected virtual string[] SessionOptions => Array.Empty<string>();

		/// <summary>A container command: prefix, verb, <see cref="SessionOptions"/>, then the operands.</summary>
		protected string[] Container(string verb, params string[] operands) =>
			ContainerPrefix.Append(verb).Concat(SessionOptions).Concat(operands).ToArray();

		/// <summary>An <c>image</c> command, with the same session options.</summary>
		protected string[] Image(string verb, params string[] operands) =>
			new[] { "image", verb }.Concat(SessionOptions).Concat(operands).ToArray();

		protected async Task<string> RunCheckedAsync(IReadOnlyList<string> args, CancellationToken ct)
		{
			var result = await Runner.RunAsync(Executable, args, ct);
			if (!result.Succeeded) {
				var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
				throw new ContainerOperationException($"{System.IO.Path.GetFileNameWithoutExtension(Executable)} {string.Join(' ', args.Take(2))} failed (exit {result.ExitCode}): {detail.Trim()}");
			}
			return result.StandardOutput;
		}

		// ---- operations --------------------------------------------------------------------------------------

		public virtual async Task<IReadOnlyList<ContainerInfo>> ListContainersAsync(CancellationToken ct = default) =>
			ParseContainers(await RunCheckedAsync(Container("list", "--all", "--format", "json"), ct));

		public virtual async Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct = default) =>
			ParseImages(await RunCheckedAsync(Image("list", "--format", "json"), ct));

		public virtual Task StartAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("start", Operand(id)), ct);
		public virtual Task StopAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("stop", Operand(id)), ct);
		public virtual Task KillAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("kill", Operand(id)), ct);
		public virtual Task DeleteAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container(DeleteContainerVerb, Operand(id)), ct);
		public virtual Task<string> InspectAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("inspect", Operand(id)), ct);
		public virtual Task PullImageAsync(string reference, CancellationToken ct = default) => RunCheckedAsync(Image("pull", Operand(reference)), ct);
		public virtual Task DeleteImageAsync(string reference, CancellationToken ct = default) => RunCheckedAsync(Image(DeleteImageVerb, Operand(reference)), ct);

		public IReadOnlyList<string> RunArguments(RunOptions options)
		{
			var args = options.ToArguments(CpusFlag).ToList();
			args.InsertRange(1, SessionOptions); // after "run", before its operands
			return ContainerPrefix.Concat(args).ToArray();
		}

		public virtual async Task<string> RunAsync(RunOptions options, CancellationToken ct = default) =>
			(await RunCheckedAsync(RunArguments(options), ct)).Trim();

		public Task<string> BuildAsync(BuildOptions options, CancellationToken ct = default) =>
			RunCheckedAsync(BuildArguments(options), ct);

		string[] BuildArguments(BuildOptions options)
		{
			var args = options.ToArguments().ToList();
			args.InsertRange(1, SessionOptions);
			return BuildPrefix.Concat(args).ToArray();
		}

		public TerminalCommand ShellCommand(string id, string shell = "sh") =>
			new(Executable, Container("exec", "-it", Operand(id), Operand(shell)));

		public TerminalCommand LogsCommand(string id) =>
			new(Executable, Container("logs", FollowFlag, Operand(id)));
	}
}
