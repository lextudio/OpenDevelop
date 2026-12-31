using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
    public sealed class LspServerLaunchSpec
    {
        public LspServerLaunchSpec(string languageId, string command, params string[] arguments)
            : this(languageId, command, null, arguments)
        {
        }

        public LspServerLaunchSpec(string languageId, string command, string workingDirectory, params string[] arguments)
        {
            LanguageId = languageId ?? throw new ArgumentNullException(nameof(languageId));
            Command = command ?? throw new ArgumentNullException(nameof(command));
            WorkingDirectory = workingDirectory;
            Arguments = arguments ?? Array.Empty<string>();
        }

        public string LanguageId { get; }

        public string Command { get; }

        public string WorkingDirectory { get; }

        public IReadOnlyList<string> Arguments { get; }

        /// <summary>
        /// Optional <c>initializationOptions</c> payload for the LSP <c>initialize</c> request
        /// (serialized as JSON). Server-specific: e.g. fsautocomplete's
        /// <c>AutomaticWorkspaceInit</c> (see FsAutoComplete docs/communication-protocol.md) makes
        /// it auto-discover and load the workspace's projects without the client driving the
        /// <c>fsharp/workspacePeek</c>/<c>fsharp/workspaceLoad</c> dance - required before
        /// documentSymbol/references/codeLens can answer for any open F# file.
        /// </summary>
        public object InitializationOptions { get; init; }

        /// <summary>
        /// The server's settings, a JSON object of sections: sent in <c>workspace/didChangeConfiguration</c> right after
        /// <c>initialized</c>, and read for the server's <c>workspace/configuration</c> requests. Null for none. Replaced
        /// while servers run by <see cref="LspServiceManager.SetSettings"/>; a running server shares its spec with the
        /// registry, so both see the new value.
        /// </summary>
        public JsonElement? Settings
        {
            get => (JsonElement?)System.Threading.Volatile.Read(ref _settings);
            set
            {
                System.Threading.Volatile.Write(ref _settings, value);
                System.Threading.Interlocked.Increment(ref _settingsVersion);
            }
        }

        /// <summary>New <see cref="Settings"/> restart the running servers instead of being sent to them (a server that reads them only at startup).</summary>
        public bool RestartOnSettingsChange { get; init; }

        /// <summary>Changes each time <see cref="Settings"/> is set.</summary>
        internal int SettingsVersion => System.Threading.Volatile.Read(ref _settingsVersion);
        int _settingsVersion;

        // Boxed so that a reader on another thread never sees half of a replaced value.
        object _settings;

        /// <summary>Optional server-to-client requests handled by a language-specific adapter.</summary>
        public IReadOnlyDictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> ClientRequestHandlers { get; init; }
        public IReadOnlyDictionary<string, Action<JsonElement>> ClientNotificationHandlers { get; init; }

        /// <summary>Inherited environment variables removed before starting the server.</summary>
        public IReadOnlyList<string> EnvironmentVariablesToRemove { get; init; } = Array.Empty<string>();

        /// <summary>Variables added to the server's environment, after <see cref="EnvironmentVariablesToRemove"/> are gone.</summary>
        public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

        /// <summary>
        /// Connects to a server that is already running instead of starting <see cref="Command"/>: the stream carries the
        /// LSP messages both ways (an extension's LanguageServerProvider). Called again after the connection is lost.
        /// </summary>
        public Func<CancellationToken, Task<System.IO.Stream>> ConnectAsync { get; init; }
        public bool SupportsCompletionSnippets { get; init; }
        /// <summary>Start the server in its workspace root (one server runs per root) instead of <see cref="WorkingDirectory"/>.</summary>
        public bool StartsInWorkspace { get; init; }

        /// <summary>
        /// Null for a file's main server; otherwise the server runs beside the main one and contributes these features
        /// (<see cref="LspServiceManager.GetCompanions"/>).
        /// </summary>
        public LspCompanionFeatures? CompanionFeatures { get; init; }

        /// <summary>Same program, arguments and working directory: a later registration of it replaces the earlier one.</summary>
        internal bool LaunchesSameServer(LspServerLaunchSpec other)
            => other != null && LanguageId == other.LanguageId && Command == other.Command && WorkingDirectory == other.WorkingDirectory
               && Arguments.SequenceEqual(other.Arguments);
    }

    /// <summary>What a companion server contributes beside a file's main server.</summary>
    [Flags]
    public enum LspCompanionFeatures
    {
        None = 0,
        Diagnostics = 1,
        CodeActions = 2,
        Formatting = 4,
        All = Diagnostics | CodeActions | Formatting,
    }

    public sealed class LspServerRegistry
    {
        readonly Dictionary<string, LspServerLaunchSpec> _specsByExtension =
            new(StringComparer.OrdinalIgnoreCase);

        public void Register(string extension, LspServerLaunchSpec spec)
        {
            if (spec is null)
                throw new ArgumentNullException(nameof(spec));
            if (spec.CompanionFeatures != null) {
                AddCompanion(NormalizeExtension(extension), spec);
                return;
            }

            _specsByExtension[NormalizeExtension(extension)] = spec;
        }

        // Companion servers by extension ('.py') or by file name pattern ('/' + the regular expression), in registration order.
        readonly Dictionary<string, List<LspServerLaunchSpec>> _companions = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, System.Text.RegularExpressions.Regex> _companionPatterns = new(StringComparer.Ordinal);

        void AddCompanion(string key, LspServerLaunchSpec spec)
        {
            if (!_companions.TryGetValue(key, out var list))
                _companions[key] = list = new List<LspServerLaunchSpec>();
            int existing = list.FindIndex(s => s.LaunchesSameServer(spec));
            if (existing >= 0)
                list[existing] = spec;
            else
                list.Add(spec);
        }

        /// <summary>
        /// The companion servers of a file, by its extension and the file name patterns it matches, in registration order;
        /// never <paramref name="main"/> itself (a companion that serves a file with no main server).
        /// </summary>
        public IReadOnlyList<LspServerLaunchSpec> GetCompanionsForFile(string fileName, LspServerLaunchSpec main)
        {
            var result = new List<LspServerLaunchSpec>();
            var extension = Path.GetExtension(fileName);
            if (!string.IsNullOrEmpty(extension) && _companions.TryGetValue(NormalizeExtension(extension), out var byExtension))
                result.AddRange(byExtension);
            var path = fileName.Replace('\\', '/');
            foreach (var (key, regex) in _companionPatterns)
                if (regex.IsMatch(path))
                    result.AddRange(_companions[key]);
            return result.Where(s => !ReferenceEquals(s, main)).Distinct().ToArray();
        }

        readonly Dictionary<string, (System.Text.RegularExpressions.Regex Regex, LspServerLaunchSpec Spec)> _specsByPattern = new(StringComparer.Ordinal);

        /// <summary>Registers a server for files whose full path (with '/' separators) matches a regular expression.</summary>
        public void RegisterFileNamePattern(string pattern, LspServerLaunchSpec spec)
        {
            if (spec is null)
                throw new ArgumentNullException(nameof(spec));
            if (spec.CompanionFeatures != null) {
                _companionPatterns["/" + pattern] = LanguageServiceRegistry.CreateFileNameRegex(pattern);
                AddCompanion("/" + pattern, spec);
                return;
            }
            _specsByPattern[pattern] = (LanguageServiceRegistry.CreateFileNameRegex(pattern), spec);
        }

        /// <summary>The server of a file: its extension's, else that of the first file name pattern it matches.</summary>
        public bool TryGetLaunchSpecForFile(string fileName, out LspServerLaunchSpec spec)
        {
            var extension = Path.GetExtension(fileName);
            if (!string.IsNullOrEmpty(extension) && TryGetLaunchSpec(extension, out spec))
                return true;
            var path = fileName.Replace('\\', '/');
            spec = _specsByPattern.Values.FirstOrDefault(entry => entry.Regex.IsMatch(path)).Spec;
            // No main server: the first companion serves the file alone.
            spec ??= GetCompanionsForFile(fileName, null).FirstOrDefault();
            return spec != null;
        }

        /// <summary>Every registered spec: main servers by extension and pattern, and companions.</summary>
        public IEnumerable<LspServerLaunchSpec> AllSpecs()
            => _specsByExtension.Values
                .Concat(_specsByPattern.Values.Select(entry => entry.Spec))
                .Concat(_companions.Values.SelectMany(list => list))
                .Distinct();

        public bool TryGetLaunchSpec(string extension, out LspServerLaunchSpec spec)
        {
            return _specsByExtension.TryGetValue(NormalizeExtension(extension), out spec!);
        }

        public static LspServerRegistry CreateDefault()
        {
            var registry = new LspServerRegistry();
            // No language registers here: F# (.fs, .fsi), C/C++ and Razor are their bindings', through the new API's
            // language servers.
            // TypeScript, CSS/SCSS/LESS, HTML, and XAML deliberately do NOT register here - each
            // has its own addin (TypeScriptBinding, CssBinding, HtmlBinding, XamlBinding) that
            // resolves its own server binary (via the shared NpmLanguageServerLocator, or - for
            // XAML - through the servers each runtime's addin registers) and registers itself directly with
            // LspServiceManager.RegisterExtension at addin startup (see XamlBinding's
            // XamlLanguageServerProvider). This registry (and the rest of Base) has no
            // business knowing that TypeScript needs a Go binary, that CSS/HTML need a Node one,
            // or that XAML needs a WPF-hosted Roslyn server - that's exactly the kind of
            // per-language knowledge the "IDE semantic service layer" is supposed to stay
            // ignorant of (see doc/technotes/language-services.md's layering rules), and it means
            // disabling e.g. XamlBinding actually stops Base from even trying to resolve
            // wpf-xaml-ls, not just from registering the extension mapping.
            return registry;
        }

        static string NormalizeExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
                throw new ArgumentException("An extension is required.", nameof(extension));

            return extension[0] == '.' ? extension : "." + extension;
        }
    }
}
