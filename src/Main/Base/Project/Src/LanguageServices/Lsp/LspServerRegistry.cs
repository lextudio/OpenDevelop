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

        /// <summary>Optional server-to-client requests handled by a language-specific adapter.</summary>
        public IReadOnlyDictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> ClientRequestHandlers { get; init; }
        public IReadOnlyDictionary<string, Action<JsonElement>> ClientNotificationHandlers { get; init; }

        /// <summary>Inherited environment variables removed before starting the server.</summary>
        public IReadOnlyList<string> EnvironmentVariablesToRemove { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Connects to a server that is already running instead of starting <see cref="Command"/>: the stream carries the
        /// LSP messages both ways (an extension's LanguageServerProvider). Called again after the connection is lost.
        /// </summary>
        public Func<CancellationToken, Task<System.IO.Stream>> ConnectAsync { get; init; }
        public bool SupportsCompletionSnippets { get; init; }
        /// <summary>Start the server in its workspace root (one server runs per root) instead of <see cref="WorkingDirectory"/>.</summary>
        public bool StartsInWorkspace { get; init; }
    }

    public sealed class LspServerRegistry
    {
        readonly Dictionary<string, LspServerLaunchSpec> _specsByExtension =
            new(StringComparer.OrdinalIgnoreCase);

        public void Register(string extension, LspServerLaunchSpec spec)
        {
            if (spec is null)
                throw new ArgumentNullException(nameof(spec));

            _specsByExtension[NormalizeExtension(extension)] = spec;
        }

        readonly Dictionary<string, (System.Text.RegularExpressions.Regex Regex, LspServerLaunchSpec Spec)> _specsByPattern = new(StringComparer.Ordinal);

        /// <summary>Registers a server for files whose full path (with '/' separators) matches a regular expression.</summary>
        public void RegisterFileNamePattern(string pattern, LspServerLaunchSpec spec)
        {
            if (spec is null)
                throw new ArgumentNullException(nameof(spec));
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
            return spec != null;
        }

        public bool TryGetLaunchSpec(string extension, out LspServerLaunchSpec spec)
        {
            return _specsByExtension.TryGetValue(NormalizeExtension(extension), out spec!);
        }

        public static LspServerRegistry CreateDefault()
        {
            var registry = new LspServerRegistry();
            // F# (.fs, .fsi) is the F# binding's: it registers fsautocomplete through the new API's language servers.
            var pylsp = new LspServerLaunchSpec("python", "pylsp");
            registry.Register(".py", pylsp);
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
