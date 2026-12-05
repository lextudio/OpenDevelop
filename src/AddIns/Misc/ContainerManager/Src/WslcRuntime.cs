using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Finds <c>wslc.exe</c>, the WSL Containers CLI: OD_WSLC_CLI, then PATH, then System32.</summary>
	public static class WslcCliLocator
	{
		public const string OverrideVariable = "OD_WSLC_CLI";

		public static string? Locate() => Locate(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable, File.Exists);

		public static string? Locate(bool isWindows, Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists)
		{
			if (!isWindows)
				return null;
			var overridePath = getEnvironmentVariable(OverrideVariable);
			if (!string.IsNullOrWhiteSpace(overridePath))
				return fileExists(overridePath) ? overridePath : null;
			foreach (var dir in (getEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
				var candidate = Path.Combine(dir.Trim('"'), "wslc.exe");
				if (fileExists(candidate))
					return candidate;
			}
			var root = getEnvironmentVariable("SystemRoot");
			if (!string.IsNullOrEmpty(root)) {
				var candidate = Path.Combine(root, "System32", "wslc.exe");
				if (fileExists(candidate))
					return candidate;
			}
			return null;
		}
	}

	/// <summary>Parsing of <c>wslc container list|image list --format json</c> (Docker-style PascalCase, one object per line).</summary>
	public static class WslcJson
	{
		public static IReadOnlyList<ContainerInfo> ParseContainers(string json)
		{
			var result = new List<ContainerInfo>();
			foreach (var item in ContainerJson.Items(json)) {
				var name = (ContainerJson.Str(item, "Names") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()?.TrimStart('/');
				var id = !string.IsNullOrEmpty(name) ? name : ContainerJson.Str(item, "ID");
				if (string.IsNullOrEmpty(id))
					continue;
				result.Add(new ContainerInfo(
					id!,
					ContainerJson.Str(item, "Image") ?? "",
					ContainerJson.ParseState(ContainerJson.Str(item, "State")),
					null,
					ParsePorts(ContainerJson.Str(item, "Ports")),
					null,
					null));
			}
			return result;
		}

		public static IReadOnlyList<ImageInfo> ParseImages(string json)
		{
			var result = new List<ImageInfo>();
			foreach (var item in ContainerJson.Items(json)) {
				var repository = ContainerJson.Str(item, "Repository");
				var tag = ContainerJson.Str(item, "Tag");
				var id = ContainerJson.Str(item, "ID");
				var reference = IsNone(repository) ? id : IsNone(tag) ? repository : repository + ":" + tag;
				if (string.IsNullOrEmpty(reference))
					continue;
				var digest = ContainerJson.Str(item, "Digest");
				result.Add(new ImageInfo(reference!, IsNone(digest) ? id : digest, ParseHumanSize(ContainerJson.Str(item, "Size"))));
			}
			return result;
		}

		static bool IsNone(string? value) => string.IsNullOrWhiteSpace(value) || value == "<none>" || value == "N/A";

		static readonly Regex PortPattern = new Regex(@"^(?:(?<addr>[^:]+):)?(?<host>\d+)->(?<container>\d+)/(?<proto>\w+)$", RegexOptions.Compiled);

		/// <summary>"0.0.0.0:8080->80/tcp, 443->443/tcp" as the CLI prints it.</summary>
		public static IReadOnlyList<PublishedPort> ParsePorts(string? text)
		{
			var list = new List<PublishedPort>();
			foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				var m = PortPattern.Match(part);
				if (m.Success)
					list.Add(new PublishedPort(m.Groups["addr"].Success ? m.Groups["addr"].Value : "0.0.0.0",
						int.Parse(m.Groups["host"].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups["container"].Value, CultureInfo.InvariantCulture), m.Groups["proto"].Value));
			}
			return list;
		}

		/// <summary>"4.2MB", "1.1 GB", "512kB" to bytes; null when it is not a size.</summary>
		public static long? ParseHumanSize(string? text)
		{
			var m = Regex.Match(text ?? "", @"^\s*(?<n>\d+(?:\.\d+)?)\s*(?<u>[kKMGT]?i?B)\s*$");
			if (!m.Success)
				return null;
			var n = double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
			var unit = m.Groups["u"].Value.ToUpperInvariant()[0];
			var factor = unit switch { 'K' => 1024d, 'M' => 1024d * 1024, 'G' => 1024d * 1024 * 1024, 'T' => 1024d * 1024 * 1024 * 1024, _ => 1d };
			return (long)(n * factor);
		}
	}

	/// <summary>
	/// The WSL Containers CLI (<c>wslc</c>, Docker-style) for Windows: verbs nested under <c>container</c> and <c>image</c>, Docker-style JSON,
	/// and a session that starts on demand instead of a service.
	/// </summary>
	public sealed class WslcRuntime : CliContainerRuntime
	{
		readonly IWslcSdk? sdk;

		public WslcRuntime() : this(WslcCliLocator.Locate, new ProcessCommandRunner()) { }

		/// <param name="sdk">When given, lifecycle, run, pull and image operations go through the SDK; the CLI still lists
		/// containers (the SDK cannot), opens shells and logs in the Terminal, and builds images, all in the SDK's session.</param>
		public WslcRuntime(Func<string?> locate, ICommandRunner runner, IWslcSdk? sdk = null) : base(locate, runner) => this.sdk = sdk;

		public override string CliName => "wslc";

		protected override string NotFoundMessage =>
			"The 'wslc' tool was not found. It ships with the WSL Containers runtime (Windows 11 with a current WSL); install or update WSL, or set OD_WSLC_CLI.";

		protected override string[] ContainerPrefix => new[] { "container" };
		protected override string[] BuildPrefix => new[] { "image" };
		protected override string DeleteContainerVerb => "remove";
		protected override string DeleteImageVerb => "remove";
		protected override string FollowFlag => "--follow";
		protected override string CpusFlag => "--cpus";
		protected override string[] SessionOptions => sdk == null ? Array.Empty<string>() : new[] { "--session", sdk.SessionName };

		protected override IReadOnlyList<ContainerInfo> ParseContainers(string json) => WslcJson.ParseContainers(json);
		protected override IReadOnlyList<ImageInfo> ParseImages(string json) => WslcJson.ParseImages(json);

		public override async Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default)
		{
			if (sdk != null) {
				IReadOnlyList<string> missing;
				try {
					missing = sdk.MissingComponents();
				} catch (ContainerOperationException ex) {
					return new RuntimeStatus(false, false, null, ex.Message);
				}
				return missing.Count > 0
					? new RuntimeStatus(true, false, sdk.Version, "WSL needs more components before containers can run: " + string.Join(", ", missing))
					: new RuntimeStatus(true, true, sdk.Version, "WSL containers are ready.");
			}
			var exe = LocatedExecutable;
			if (exe == null)
				return new RuntimeStatus(false, false, null, OperatingSystem.IsWindows() ? NotFoundMessage : "WSL containers are only available on Windows.");
			var version = await Runner.RunAsync(exe, new[] { "version" }, ct);
			// The container session starts on demand, so a successful listing is what "running" means here.
			var probe = await Runner.RunAsync(exe, new[] { "container", "list", "--format", "json" }, ct);
			var versionText = version.Succeeded ? version.StandardOutput.Trim() : null;
			return probe.Succeeded
				? new RuntimeStatus(true, true, versionText, "WSL container session is running.")
				: new RuntimeStatus(true, false, versionText, "The WSL container session is not available: " + FirstLine(probe.StandardError, probe.StandardOutput));
		}

		static string FirstLine(params string[] texts) =>
			texts.Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0)?.Split('\n')[0].Trim() ?? "no details";

		// The session starts on demand and is released with the IDE; there is no separate service to start or stop.
		public override Task StartSystemAsync(CancellationToken ct = default) =>
			sdk != null ? Task.CompletedTask : RunCheckedAsync(new[] { "container", "list", "--format", "json" }, ct);
		public override Task StopSystemAsync(CancellationToken ct = default) =>
			RunCheckedAsync(sdk != null ? new[] { "session", "terminate", "--session", sdk.SessionName } : new[] { "session", "terminate" }, ct);

		public override Task StartAsync(string id, CancellationToken ct = default) => sdk != null ? Sdk(sdk.StartAsync(Operand(id), ct)) : base.StartAsync(id, ct);
		public override Task StopAsync(string id, CancellationToken ct = default) => sdk != null ? Sdk(sdk.StopAsync(Operand(id), false, ct)) : base.StopAsync(id, ct);
		public override Task KillAsync(string id, CancellationToken ct = default) => sdk != null ? Sdk(sdk.StopAsync(Operand(id), true, ct)) : base.KillAsync(id, ct);
		public override Task DeleteAsync(string id, CancellationToken ct = default) => sdk != null ? Sdk(sdk.DeleteAsync(Operand(id), ct)) : base.DeleteAsync(id, ct);
		public override Task<string> InspectAsync(string id, CancellationToken ct = default) => sdk != null ? Sdk(sdk.InspectAsync(Operand(id), ct)) : base.InspectAsync(id, ct);
		public override Task PullImageAsync(string reference, CancellationToken ct = default) => sdk != null ? Sdk(sdk.PullImageAsync(Operand(reference), ct)) : base.PullImageAsync(reference, ct);
		public override Task DeleteImageAsync(string reference, CancellationToken ct = default) => sdk != null ? Sdk(sdk.DeleteImageAsync(Operand(reference), ct)) : base.DeleteImageAsync(reference, ct);
		public override Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct = default) => sdk != null ? Sdk(sdk.ListImagesAsync(ct)) : base.ListImagesAsync(ct);
		public override async Task<string> RunAsync(RunOptions options, CancellationToken ct = default)
		{
			if (sdk == null)
				return await base.RunAsync(options, ct);
			if (options.Cpus != null || !string.IsNullOrWhiteSpace(options.Memory))
				throw new ContainerOperationException("WSL containers take CPU and memory limits per session, not per container; leave CPUs and Memory empty.");
			return await Sdk(sdk.RunAsync(options, ct));
		}

		// SDK failures surface as exceptions of their own; the pad only knows ContainerOperationException.
		static async Task Sdk(Task task)
		{
			try {
				await task;
			} catch (ContainerOperationException) {
				throw;
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				throw new ContainerOperationException("WSL containers: " + ex.Message);
			}
		}

		static async Task<T> Sdk<T>(Task<T> task)
		{
			try {
				return await task;
			} catch (ContainerOperationException) {
				throw;
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				throw new ContainerOperationException("WSL containers: " + ex.Message);
			}
		}
	}

	public static class ContainerRuntimeFactory
	{
		/// <summary>wslc on Windows, Apple's container tool elsewhere (which reports itself unavailable off macOS).</summary>
		public static IContainerRuntime CreateDefault() => OperatingSystem.IsWindows()
			? new WslcRuntime(WslcCliLocator.Locate, new ProcessCommandRunner(), new WslcSdkBinding())
			: new AppleContainerRuntime();
	}
}
