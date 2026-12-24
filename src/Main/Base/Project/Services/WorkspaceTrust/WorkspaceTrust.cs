using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>Whether the open workspace may execute code that came from its own folder.</summary>
	public enum TrustState
	{
		Trusted,
		Restricted
	}

	/// <summary>An operation that can execute workspace-supplied code. See doc/technotes/workspace-trust.md.</summary>
	[Flags]
	public enum TrustCapability
	{
		None = 0,
		/// <summary>Third-party Roslyn analyzers and source generators, loaded into the IDE process.</summary>
		LoadAnalyzers = 1,
		/// <summary>Anything that runs MSBuild targets: restore, build, clean, reference resolution, slnx migration.</summary>
		ExecuteBuild = 2,
		/// <summary>Run, debug or test the project's output.</summary>
		RunProgram = 4,
		/// <summary>Designers (the Design tab and other secondary views), which load project assemblies and run control constructors.</summary>
		LoadProjectAssemblies = 8,
		/// <summary>A shell in the workspace folder.</summary>
		LaunchTerminal = 16,
		/// <summary>Language services: completion, diagnostics, navigation, semantic colouring. Needs references, so it also starts language hosts.</summary>
		SemanticAnalysis = 32,
	}

	public sealed class WorkspaceNotTrustedException : InvalidOperationException
	{
		public TrustCapability Capability { get; }

		public WorkspaceNotTrustedException(TrustCapability capability)
			: base(WorkspaceTrust.DescribeDenial(capability))
		{
			Capability = capability;
		}
	}

	public interface IWorkspaceTrustService
	{
		/// <summary>False when trust is switched off: every capability is then allowed.</summary>
		bool IsEnabled { get; }

		/// <summary>The trust root of the open workspace, or null when none is open.</summary>
		string CurrentWorkspaceRoot { get; }

		TrustState CurrentState { get; }

		/// <summary>
		/// Increases every time the open workspace changes or its trust decision changes. A long-running
		/// operation records it when it starts and drops its result when it no longer matches, so work
		/// started for workspace A can never publish into workspace B (see <see cref="WorkspaceTrust.CaptureEpoch"/>).
		/// </summary>
		long Epoch { get; }

		IReadOnlyList<string> TrustedRoots { get; }

		/// <summary>Raised after the current workspace or the trusted list changed the current state.</summary>
		event EventHandler TrustChanged;

		TrustState GetState(string path);

		/// <summary>The folder a trust decision for a solution or project file applies to.</summary>
		string GetTrustRoot(string solutionOrProjectFile);

		/// <summary>False for a filesystem root or the user profile folder: trusting those covers far too much.</summary>
		bool CanTrustRoot(string path);

		void SetCurrentWorkspace(string root);

		void Trust(string root, string source = "user");

		void Revoke(string root);

		bool IsAllowed(TrustCapability capability);
	}

	public static class WorkspaceTrust
	{
		public static bool IsAllowed(TrustCapability capability)
		{
			return SD.GetService<IWorkspaceTrustService>()?.IsAllowed(capability) ?? true;
		}

		/// <summary>The current workspace epoch; 0 when no trust service is registered.</summary>
		public static long CaptureEpoch()
		{
			return SD.GetService<IWorkspaceTrustService>()?.Epoch ?? 0;
		}

		/// <summary>
		/// True while <paramref name="epoch"/> still names the workspace and trust decision the caller started under
		/// and <paramref name="capability"/> is still allowed. Check it again when a result arrives, before it touches the UI.
		/// </summary>
		public static bool IsCurrent(long epoch, TrustCapability capability)
		{
			return CaptureEpoch() == epoch && IsAllowed(capability);
		}

		/// <summary>Returns whether the operation may run; when not, tells the user why in the status bar.</summary>
		public static bool Demand(TrustCapability capability)
		{
			if (IsAllowed(capability))
				return true;
			string message = DescribeDenial(capability);
			LoggingService.Info(message);
			try {
				// As a ${res:} reference, so the status bar shows it again in a newly chosen UI language.
				SD.StatusBar?.SetMessage("${res:" + DenialKey(capability) + "}");
			} catch (Exception) {
				// No workbench yet (start-up, tools): the log line above is enough.
			}
			return false;
		}

		public static void ThrowIfDenied(TrustCapability capability)
		{
			if (!IsAllowed(capability))
				throw new WorkspaceNotTrustedException(capability);
		}

		/// <summary>
		/// A UI string from the resource files (StringResources*.resx), or <paramref name="english"/> when the resource
		/// service is not running (unit tests, tools) or has no such key. A Keystone Shell product puts its own name in it.
		/// </summary>
		public static string Text(string key, string english)
		{
			string text;
			try {
				text = ResourceService.GetString(key) ?? english;
			} catch (Exception) {
				text = english;
			}
			return ShellProduct.Current == null ? text : text.Replace("OpenDevelop", ShellProduct.DisplayName);
		}

		static string DenialKey(TrustCapability capability) => "WorkspaceTrust.Denied." + capability switch {
			TrustCapability.LoadAnalyzers or TrustCapability.ExecuteBuild or TrustCapability.RunProgram
				or TrustCapability.LoadProjectAssemblies or TrustCapability.LaunchTerminal or TrustCapability.SemanticAnalysis => capability.ToString(),
			_ => "Default"
		};

		public static string DescribeDenial(TrustCapability capability)
		{
			var (name, what) = capability switch {
				TrustCapability.LoadAnalyzers => ("LoadAnalyzers", "Loading analyzers and source generators"),
				TrustCapability.ExecuteBuild => ("ExecuteBuild", "Restoring and building"),
				TrustCapability.RunProgram => ("RunProgram", "Running, debugging and testing"),
				TrustCapability.LoadProjectAssemblies => ("LoadProjectAssemblies", "Loading project assemblies in a designer"),
				TrustCapability.LaunchTerminal => ("LaunchTerminal", "Starting a terminal"),
				TrustCapability.SemanticAnalysis => ("SemanticAnalysis", "Semantic analysis"),
				_ => ("Default", "This operation")
			};
			return Text("WorkspaceTrust.Denied." + name,
				what + " is disabled because this workspace is in Restricted Mode. Use Tools > Workspace Trust to trust it.");
		}

		/// <summary>Part of the language-service cache fingerprint: a restricted snapshot has no resolved references.</summary>
		public static string FingerprintToken()
		{
			var service = SD.GetService<IWorkspaceTrustService>();
			return service != null && service.IsEnabled && service.CurrentState == TrustState.Restricted ? "restricted" : "trusted";
		}
	}

	public sealed class WorkspaceTrustService : IWorkspaceTrustService
	{
		sealed class Entry
		{
			public string Path { get; set; }
			public DateTime TrustedAt { get; set; }
			public string Source { get; set; }
			[System.Text.Json.Serialization.JsonIgnore]
			public string Canonical { get; set; }
		}

		sealed class StoreFile
		{
			public int Version { get; set; } = 1;
			public List<Entry> Trusted { get; set; } = new List<Entry>();
		}

		static readonly StringComparison PathComparison =
			OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

		readonly object gate = new object();
		readonly string storePath;
		List<Entry> entries;
		// Revocation is persisted immediately, but cannot unload code already running in this
		// process. Keep grants already issued in this session until the next process start.
		readonly HashSet<string> sessionRevokedRoots = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
		string currentRoot;
		string currentCanonicalRoot;
		long epoch;

		public WorkspaceTrustService() : this(DefaultStorePath(), DefaultEnabled())
		{
		}

		public WorkspaceTrustService(string storePath, bool enabled)
		{
			this.storePath = storePath;
			IsEnabled = enabled;
		}

		public bool IsEnabled { get; }

		public long Epoch => Interlocked.Read(ref epoch);

		public event EventHandler TrustChanged;

		static string DefaultStorePath()
		{
			string directory = null;
			try {
				directory = SD.PropertyService?.ConfigDirectory?.ToString();
			} catch (Exception) {
			}
			if (string.IsNullOrEmpty(directory))
				directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "OpenDevelop");
			return Path.Combine(directory, "workspace-trust.json");
		}

		public static bool DefaultEnabled()
		{
			switch (Environment.GetEnvironmentVariable("OD_WORKSPACE_TRUST")) {
				case "0":
					return false;
				case "1":
					return true;
				default:
					return !TestMode.IsActive;
			}
		}

		public string CurrentWorkspaceRoot {
			get { lock (gate) return currentRoot; }
		}

		public TrustState CurrentState {
			get {
				string root;
				lock (gate)
					root = currentCanonicalRoot;
				return root == null ? TrustState.Trusted : StateOfCanonical(root);
			}
		}

		public IReadOnlyList<string> TrustedRoots {
			get {
				lock (gate)
					return Entries().Select(e => e.Path).ToList();
			}
		}

		public TrustState GetState(string path)
		{
			if (!IsEnabled)
				return TrustState.Trusted;
			if (string.IsNullOrEmpty(path))
				return TrustState.Restricted;
			return StateOfCanonical(Canonical(Normalize(path)));
		}

		// Both sides are compared by their real location, so a link inside a trusted folder that points at an
		// untrusted one is untrusted, and a link that points into a trusted folder from outside is trusted
		// only because its target is.
		TrustState StateOfCanonical(string canonical)
		{
			lock (gate)
				return Entries().Any(e => IsUnder(canonical, e.Canonical ?? e.Path)) || sessionRevokedRoots.Any(root => IsUnder(canonical, root))
					? TrustState.Trusted : TrustState.Restricted;
		}

		public string GetTrustRoot(string solutionOrProjectFile)
		{
			string directory = Normalize(Path.GetDirectoryName(Path.GetFullPath(solutionOrProjectFile)));
			for (string probe = directory; probe != null; probe = Path.GetDirectoryName(probe)) {
				string git = Path.Combine(probe, ".git");
				if (Directory.Exists(git) || File.Exists(git))
					return CanTrustRoot(probe) ? Normalize(probe) : directory;
			}
			return directory;
		}

		public bool CanTrustRoot(string path)
		{
			if (string.IsNullOrEmpty(path))
				return false;
			string full = Normalize(path);
			if (Path.GetPathRoot(full) is string root && string.Equals(Normalize(root), full, PathComparison))
				return false;
			string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			return string.IsNullOrEmpty(profile) || !string.Equals(Normalize(profile), full, PathComparison);
		}

		public void SetCurrentWorkspace(string root)
		{
			// The epoch moves first: anything started for the previous workspace is stale from this point on,
			// even when the new workspace ends up in the same trust state.
			Interlocked.Increment(ref epoch);
			string normalized = string.IsNullOrEmpty(root) ? null : Normalize(root);
			string canonical = normalized == null ? null : Canonical(normalized);
			TrustState before = CurrentState;
			lock (gate) {
				currentRoot = normalized;
				currentCanonicalRoot = canonical;
			}
			if (CurrentState != before || root != null)
				RaiseTrustChanged();
		}

		public void Trust(string root, string source = "user")
		{
			if (!CanTrustRoot(root))
				throw new ArgumentException("This folder is too broad to trust: " + root, nameof(root));
			string full = Normalize(root);
			lock (gate) {
				var list = Entries();
				if (list.Any(e => string.Equals(e.Path, full, PathComparison)))
					return;
				list.Add(new Entry { Path = full, Canonical = Canonical(full), TrustedAt = DateTime.UtcNow, Source = source });
				Save();
			}
			Interlocked.Increment(ref epoch);
			RaiseTrustChanged();
		}

		public void Revoke(string root)
		{
			string full = Normalize(root);
			lock (gate) {
				if (Entries().RemoveAll(e => string.Equals(e.Path, full, PathComparison)) == 0)
					return;
				sessionRevokedRoots.Add(Canonical(full));
				Save();
			}
			Interlocked.Increment(ref epoch);
			RaiseTrustChanged();
		}

		public bool IsAllowed(TrustCapability capability)
		{
			return !IsEnabled || CurrentState == TrustState.Trusted;
		}

		void RaiseTrustChanged()
		{
			TrustChanged?.Invoke(this, EventArgs.Empty);
		}

		List<Entry> Entries()
		{
			if (entries != null)
				return entries;
			entries = new List<Entry>();
			try {
				if (File.Exists(storePath)) {
					var store = JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(storePath), JsonOptions);
					if (store?.Trusted != null)
						entries.AddRange(store.Trusted.Where(e => !string.IsNullOrWhiteSpace(e.Path)));
					foreach (var entry in entries)
						entry.Canonical = Canonical(Normalize(entry.Path));
				}
			} catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) {
				// An unreadable store means nothing is trusted; the file is left alone until the next
				// explicit decision rewrites it.
				LoggingService.Warn("Could not read " + storePath + "; no folder is trusted until it is fixed.", ex);
			}
			return entries;
		}

		static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions {
			WriteIndented = true,
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase
		};

		void Save()
		{
			string directory = Path.GetDirectoryName(storePath);
			if (!string.IsNullOrEmpty(directory))
				Directory.CreateDirectory(directory);
			string temp = storePath + ".tmp";
			File.WriteAllText(temp, JsonSerializer.Serialize(new StoreFile { Trusted = entries }, JsonOptions));
			File.Move(temp, storePath, overwrite: true);
		}

		static string Normalize(string path)
		{
			string full = Path.GetFullPath(path);
			string root = Path.GetPathRoot(full) ?? string.Empty;
			if (full.Length > root.Length)
				full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			return full;
		}

		/// <summary>
		/// The path with every existing symbolic link resolved. The part below the deepest existing
		/// ancestor is appended as written. An unreadable link leaves the path as it was.
		/// </summary>
		internal static string Canonical(string full) => Canonical(full, 0);

		static string Canonical(string full, int depth)
		{
			if (depth > 16)
				return full; // a link cycle: leave the path as written
			try {
				string root = Path.GetPathRoot(full) ?? string.Empty;
				string resolved = root;
				string[] parts = full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
				bool exists = true;
				foreach (string part in parts) {
					resolved = Path.Combine(resolved, part);
					if (!exists)
						continue;
					FileSystemInfo info = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
					if (!info.Exists) {
						exists = false;
						continue;
					}
					if (info.LinkTarget != null && info.ResolveLinkTarget(true) is FileSystemInfo target)
						// The target can itself sit below links (/var -> /private/var), so resolve it the same way.
						resolved = Canonical(Normalize(target.FullName), depth + 1);
				}
				return resolved;
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) {
				return full;
			}
		}

		static bool IsUnder(string path, string root)
		{
			if (string.Equals(path, root, PathComparison))
				return true;
			string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
			return path.StartsWith(prefix, PathComparison);
		}
	}
}
