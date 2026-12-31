using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.ILSpy.Util;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	public static class LspServiceManager
	{
		static readonly LspServerRegistry registry = LspServerRegistry.CreateDefault();
		static readonly Dictionary<string, LspLanguageService> services = new(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, string> rootByKey = new(StringComparer.OrdinalIgnoreCase);
		static readonly object syncRoot = new();
		static int lifecycleHooked;
		static FolderWorkspace.Session folder;
		internal static FolderWorkspace.Session Folder { get { lock (syncRoot) return folder; } }

		// A folder owns all LSP instances resolved during this opening, including loose files.
		// A same-path reopen gets a fresh cache. Retire loose-file instances on entry as well.
		internal static void ChangeFolder(FolderWorkspace.Session next)
		{
			LspLanguageService[] previous;
			lock (syncRoot) {
				folder?.Close();
				previous = services.Values.ToArray();
				foreach (var service in previous)
					service.Retire();
				services.Clear();
				rootByKey.Clear();
				folder = next;
			}
			Task.WhenAll(previous.Select(service => Task.Run(async () => await service.DisposeAsync())))
				.GetAwaiter().GetResult();
		}

		/// <summary>
		/// One server runs per workspace root and nothing else ever stopped one: closing a document
		/// or a solution left it running for the rest of the IDE's life, so every project opened in a
		/// session added a process (21 XAML servers were measured in one integration run, one per
		/// test workspace). A server now ends with the solution its workspace belongs to; a file
		/// that is still open and asks again simply starts a fresh one.
		/// </summary>
		static void EnsureLifecycleHooked()
		{
			if (Interlocked.Exchange(ref lifecycleHooked, 1) != 0)
				return;
			LspLanguageService.UserInterface ??= new LspUserInterface();
			MessageBus<SolutionClosedMessageEventArgs>.Subscribers += (_, e) => ReleaseServicesFor(e.Solution);
			FileUtility.FileSaved += (_, e) => NotifySaved(e.FileName);
		}

		// A service that does not have the file open, or whose server does not ask for it, ignores this.
		static void NotifySaved(string fileName)
		{
			LspLanguageService[] running;
			lock (syncRoot)
				running = services.Values.ToArray();
			foreach (var service in running)
				service.NotifySavedAsync(fileName).ContinueWith(
					t => LoggingService.Warn("LspServiceManager: telling a language server about a save failed: " + t.Exception?.GetBaseException().Message),
					TaskContinuationOptions.OnlyOnFaulted);
		}

		/// <summary>The matching symbols of every workspace a running server serves. Starts no server.</summary>
		public static async Task<IReadOnlyList<SymbolNavigationNode>> FindWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken)
		{
			LspLanguageService[] running;
			lock (syncRoot)
				running = services.Values.ToArray();
			var found = await Task.WhenAll(running.Select(service => service.FindWorkspaceSymbolsAsync(query, cancellationToken))).ConfigureAwait(false);
			return found.SelectMany(symbols => symbols).Where(symbol => File.Exists(symbol.Target.FileName)).ToArray();
		}

		static IWorkspaceTrustService hookedTrust;

		// Restricted Mode must not inherit a server started for a trusted workspace: a server rooted outside
		// the closed solution (a loose or linked file, a folder workspace) is not released by the solution-closed
		// handler, and it was started with the previous workspace's trust. Entering a restricted workspace
		// therefore stops every server this process holds. Re-checked on every resolve so a replaced service
		// (a new IDE service container) is followed rather than the first one ever seen.
		static void EnsureTrustHooked()
		{
			var trust = SD.GetService<IWorkspaceTrustService>();
			if (ReferenceEquals(trust, hookedTrust))
				return;
			if (hookedTrust != null)
				hookedTrust.TrustChanged -= OnTrustChanged;
			hookedTrust = trust;
			if (trust != null)
				trust.TrustChanged += OnTrustChanged;
		}

		static void OnTrustChanged(object sender, EventArgs e)
		{
			if (sender is IWorkspaceTrustService trust && !trust.IsAllowed(TrustCapability.SemanticAnalysis))
				ReleaseAllServices();
		}

		/// <summary>Stops every language server this process holds. Returns how many were released.</summary>
		internal static int ReleaseAllServices()
		{
			List<LspLanguageService> released;
			lock (syncRoot) {
				released = services.Values.ToList();
				foreach (var service in released)
					service.Retire();
				services.Clear();
				rootByKey.Clear();
			}
			foreach (var service in released) {
				Task.Run(async () => {
					try {
						await service.DisposeAsync();
					} catch (Exception ex) {
						LoggingService.Warn("LspServiceManager: stopping a language server failed: " + ex.Message);
					}
				});
			}
			if (released.Count > 0)
				LoggingService.Info($"LspServiceManager: released {released.Count} language server(s) on entering Restricted Mode");
			return released.Count;
		}

		static void ReleaseServicesFor(ISolution solution)
		{
			var directories = new List<string>();
			if (solution.Directory is { } solutionDirectory)
				directories.Add(solutionDirectory.ToString());
			foreach (var project in solution.Projects)
				if (project.Directory is { } projectDirectory)
					directories.Add(projectDirectory.ToString());
			ReleaseServicesUnder(directories);
		}

		/// <summary>Stops every server whose workspace root is one of <paramref name="directories"/>
		/// or lies below one. Returns how many were released.</summary>
		public static int ReleaseServicesUnder(IEnumerable<string> directories)
		{
			var roots = directories.Where(d => !string.IsNullOrEmpty(d)).Select(Normalize).ToArray();
			List<LspLanguageService> released;
			lock (syncRoot) {
				var keys = rootByKey.Where(p => roots.Any(root => IsUnder(Normalize(p.Value), root))).Select(p => p.Key).ToList();
				released = keys.Select(key => services[key]).ToList();
				foreach (var key in keys) {
					services.Remove(key);
					rootByKey.Remove(key);
				}
			}
			foreach (var service in released) {
				// Off the caller's thread: solution close runs on the UI thread, and the LSP
				// shutdown handshake is a round-trip to the server.
				Task.Run(async () => {
					try {
						await service.DisposeAsync();
					} catch (Exception ex) {
						LoggingService.Warn("LspServiceManager: stopping a language server failed: " + ex.Message);
					}
				});
			}
			if (released.Count > 0)
				LoggingService.Info($"LspServiceManager: released {released.Count} language server(s) for closed workspace(s)");
			return released.Count;
		}

		/// <summary>How many language servers are currently held (running or startable).</summary>
		public static int ServiceCount { get { lock (syncRoot) return services.Count; } }

		static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

		static bool IsUnder(string path, string root) =>
			string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
			|| path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Allows addins to register additional LSP server mappings at startup.
		/// Called by addin startup commands, not from the Base project.
		/// </summary>
		public static void RegisterExtension(string extension, LspServerLaunchSpec spec)
		{
			if (spec is null)
				throw new ArgumentNullException(nameof(spec));
			lock (syncRoot) {
				registry.Register(extension, spec);
			}
		}

		/// <summary>As <see cref="RegisterExtension"/>, for the files whose full path matches a regular expression.</summary>
		public static void RegisterFileNamePattern(string pattern, LspServerLaunchSpec spec)
		{
			lock (syncRoot) {
				registry.RegisterFileNamePattern(pattern, spec);
			}
		}

		/// <summary>
		/// Replaces the settings of every registered server of <paramref name="languageId"/>, and tells the running ones in
		/// <c>workspace/didChangeConfiguration</c>. Returns how many running servers were told.
		/// </summary>
		public static int SetSettings(string languageId, JsonElement settings)
		{
			LspLanguageService[] running;
			lock (syncRoot) {
				foreach (var spec in registry.AllSpecs())
					if (string.Equals(spec.LanguageId, languageId, StringComparison.OrdinalIgnoreCase))
						spec.Settings = settings;
				running = services.Values.Where(service => string.Equals(service.LanguageId, languageId, StringComparison.OrdinalIgnoreCase)).ToArray();
			}
			LoggingService.Info($"LspServiceManager: new settings for '{languageId}' ({running.Length} running server(s))");
			foreach (var service in running)
				(service.RestartsOnSettingsChange ? service.RestartAsync() : service.NotifySettingsChangedAsync()).ContinueWith(
					t => LoggingService.Warn("LspServiceManager: telling a language server its new settings failed: " + t.Exception?.GetBaseException().Message),
					TaskContinuationOptions.OnlyOnFaulted);
			return running.Length;
		}

		public static LspLanguageService GetService(string fileName)
		{
			LspServerLaunchSpec spec;
			lock (syncRoot) {
				if (!registry.TryGetLaunchSpecForFile(fileName, out spec)) {
					LoggingService.Debug($"LspServiceManager: no launch spec for '{fileName}'");
					return null;
				}
			}

			return GetService(fileName, spec);
		}

		/// <summary>
		/// The running companion servers of a file whose main server was started from <paramref name="main"/>, with the
		/// features each contributes; empty when there are none or the workspace is not trusted.
		/// </summary>
		public static IReadOnlyList<(LspLanguageService Service, LspCompanionFeatures Features)> GetCompanions(string fileName, LspServerLaunchSpec main)
		{
			IReadOnlyList<LspServerLaunchSpec> specs;
			lock (syncRoot)
				specs = registry.GetCompanionsForFile(fileName, main);
			if (specs.Count == 0)
				return Array.Empty<(LspLanguageService, LspCompanionFeatures)>();
			var result = new List<(LspLanguageService, LspCompanionFeatures)>(specs.Count);
			foreach (var spec in specs) {
				var service = GetService(fileName, spec);
				if (service != null)
					result.Add((service, spec.CompanionFeatures ?? LspCompanionFeatures.None));
			}
			return result;
		}

		/// <summary>
		/// The service for <paramref name="fileName"/> started from <paramref name="spec"/>, for a
		/// caller whose launch depends on the file rather than only its extension (the XAML server
		/// is started per framework and per project). One server runs per distinct launch - language,
		/// command line and workspace root - so two specs that differ only in arguments never share
		/// a process.
		/// </summary>
		public static LspLanguageService GetService(string fileName, LspServerLaunchSpec spec)
		{
			if (spec is null)
				throw new ArgumentNullException(nameof(spec));
			EnsureLifecycleHooked();
			lock (syncRoot)
				EnsureTrustHooked();
			var handlerKey = spec.ClientRequestHandlers is null ? string.Empty : string.Join("\0", spec.ClientRequestHandlers.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ":" + p.Value.Method.Module.ModuleVersionId + ":" + p.Value.Method.MetadataToken + ":" + RuntimeHelpers.GetHashCode(p.Value.Target ?? p.Value)));
			lock (syncRoot) {
				if (!WorkspaceTrust.IsAllowed(TrustCapability.SemanticAnalysis))
					return null;
				var rootPath = FindWorkspaceRoot(fileName);
				var key = spec.LanguageId + "\0" + spec.Command + "\0" + string.Join("\0", spec.Arguments) + "\0" + string.Join("\0", spec.EnvironmentVariablesToRemove)
					+ "\0" + string.Join("\0", spec.Environment.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) + "\0" + handlerKey + "\0" + rootPath;
				if (!services.TryGetValue(key, out var service)) {
					var rootUri = new Uri(rootPath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
						? rootPath
						: rootPath + Path.DirectorySeparatorChar).AbsoluteUri;
					// One line per server started, naming the file that caused it: which process
					// answers a document is otherwise invisible, and two specs for one extension
					// (the XAML server runs per framework) are easy to confuse.
					LoggingService.Info($"LspServiceManager: starting '{spec.LanguageId}' server for '{fileName}': {spec.Command} {string.Join(" ", spec.Arguments)} (root {rootPath})");
					service = new LspLanguageService(spec, rootUri);
					services[key] = service;
					rootByKey[key] = rootPath;
				}
				return service;
			}
		}

		static string FindWorkspaceRoot(string fileName)
		{
			var folder = Folder?.Root;
			if (folder != null && FolderWorkspace.ContainsFile(folder, fileName))
				return folder;
			// An unsaved file has a relative name; documents are named to the server by their full path, too.
			var requestedDirectory = Path.GetDirectoryName(Path.GetFullPath(fileName)) ?? Environment.CurrentDirectory;
			var directory = new DirectoryInfo(requestedDirectory);
			while (directory != null) {
				if (ContainsWorkspaceFile(directory.FullName))
					return directory.FullName;
				directory = directory.Parent;
			}
			return requestedDirectory;
		}

		/// <summary>
		/// A solution (.sln/.slnx/.slnf) or MSBuild project (.csproj, .vbproj, .fsproj, ...) file.
		/// Not the "*.sln*"/"*.*proj" wildcards this used to be: .NET matches those case-insensitively
		/// on macOS and Windows, so any file whose name merely ENDS in "proj" counted - measured, a
		/// hidden temp file ".com.openai.codex.L2pRoJ" in $TMPDIR made the whole temp folder a
		/// "workspace", and every temporary project's server was rooted there.
		/// </summary>
		static bool IsWorkspaceFile(string path)
		{
			var name = Path.GetFileName(path);
			if (name.StartsWith(".", StringComparison.Ordinal))
				return false;
			var extension = Path.GetExtension(name);
			if (extension.Equals(".sln", StringComparison.OrdinalIgnoreCase)
			    || extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase)
			    || extension.Equals(".slnf", StringComparison.OrdinalIgnoreCase))
				return true;
			return extension.Length > ".proj".Length
			       && extension.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
			       && extension.Skip(1).All(char.IsAsciiLetter);
		}

		static bool ContainsWorkspaceFile(string directory)
		{
			// Editor hover and other delayed UI work may run after a test/project has deleted its
			// temporary workspace. Directory.Exists alone cannot close the check/enumerate race,
			// so enumeration itself must tolerate the directory (or a mounted ancestor) vanishing.
			try {
				return Directory.EnumerateFiles(directory).Any(IsWorkspaceFile);
			} catch (DirectoryNotFoundException) {
				return false;
			} catch (IOException) {
				return false;
			} catch (UnauthorizedAccessException) {
				return false;
			}
		}
	}
}
