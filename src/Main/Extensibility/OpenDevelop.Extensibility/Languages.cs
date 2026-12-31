using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Languages
{
	/// <summary>
	/// A language server the IDE starts for files with the given extensions: it then provides their completion, hover,
	/// diagnostics, formatting, outline and navigation through the IDE's own LSP client.
	/// </summary>
	/// <param name="LanguageId">The LSP language id, such as <c>blueprint</c>.</param>
	/// <param name="Extensions">The file name extensions with their dot, such as <c>.blp</c>.</param>
	/// <param name="Executable">The server program's full path; empty when the IDE connects to <see cref="PipeName"/>.</param>
	/// <param name="Arguments">Its command-line arguments, such as <c>lsp</c>.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record LanguageServerRegistration(string LanguageId, IReadOnlyList<string> Extensions, string Executable, IReadOnlyList<string> Arguments)
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <summary>
		/// The local pipe (a <see cref="System.IO.Pipes.NamedPipeServerStream"/>) the IDE connects to for each server
		/// session instead of starting <see cref="Executable"/>; a <see cref="LanguageServerProvider"/>'s connections.
		/// </summary>
		public string? PipeName { get; init; }

		/// <summary>
		/// Glob patterns for files the server serves that <see cref="Extensions"/> do not tell, such as <c>Dockerfile</c> or
		/// <c>Dockerfile.*</c>; they match as <see cref="Editor.DocumentFilter.FromGlobPattern(string)"/> does. A file whose
		/// extension has a language service of its own stays with that service.
		/// </summary>
		public IReadOnlyList<string>? FileNamePatterns { get; init; }

		/// <summary>The folder <see cref="Executable"/> starts in (a full path); null for the IDE's choice.</summary>
		public string? WorkingDirectory { get; init; }

		/// <summary>
		/// The server's own <c>initializationOptions</c> for LSP's <c>initialize</c> request, as a JSON object such as
		/// <c>{"AutomaticWorkspaceInit":true}</c>; null to send none.
		/// </summary>
		public string? InitializationOptions { get; init; }

		/// <summary>
		/// The server's settings, as a JSON object of sections such as <c>{"powershell":{"codeFormatting":{...}}}</c>; null for
		/// none. The IDE sends them in LSP's <c>workspace/didChangeConfiguration</c> right after <c>initialized</c> (again
		/// whenever the server restarts), and answers the server's <c>workspace/configuration</c> requests from them: a
		/// dotted section such as <c>powershell.rename</c> names a nested object, and a section the settings lack is null.
		/// A top-level <c>$folders</c> member, an object from a folder's full path to settings of the same shape, gives parts
		/// of the workspace settings of their own (such as each project's interpreter): each of those folders is also a
		/// workspace folder of the server, a <c>workspace/configuration</c> request whose <c>scopeUri</c> lies in one is
		/// answered from the innermost one's settings, and <c>$folders</c> itself is never sent to the server.
		/// </summary>
		public string? Settings { get; init; }

		/// <summary>
		/// Whether new <see cref="Settings"/> (from <see cref="LanguagesExtensibility.SetLanguageServerSettingsAsync"/>) restart the
		/// running servers instead of being sent in <c>workspace/didChangeConfiguration</c>: for a server that reads its settings
		/// only when it starts, such as ty. The open documents are opened again in the new process.
		/// </summary>
		public bool RestartOnSettingsChange { get; init; }

		/// <summary>
		/// For a XAML server: the XAML runtime it serves, such as <c>MicrosoftWpf</c>, <c>LibreWpf</c>, <c>MicrosoftWinUI</c>,
		/// <c>Uno</c> or a designer's own dialect key. Each <c>.xaml</c> file then goes to the server of its own runtime (its
		/// project's), so servers for different runtimes do not replace one another; the IDE adds
		/// <c>--workspace &lt;project folder&gt;</c> to the arguments. <see cref="Extensions"/> must be just <c>.xaml</c>.
		/// </summary>
		public string? XamlRuntime { get; init; }

		/// <summary>
		/// Start the server in the folder of the solution or project of the file it serves (else the file's own folder);
		/// the IDE then runs one server per such folder. Not with <see cref="WorkingDirectory"/>.
		/// </summary>
		public bool StartsInWorkspace { get; init; }

		/// <summary>Environment variables the IDE's own process has that the server must not inherit, such as <c>DOTNET_ROOT</c>.</summary>
		public IReadOnlyList<string>? EnvironmentVariablesToRemove { get; init; }

		/// <summary>
		/// Variables added to the server's environment, on top of the IDE's and after
		/// <see cref="EnvironmentVariablesToRemove"/>, such as the paths a server reads from variables only; null or empty adds
		/// none. Not with <see cref="PipeName"/>, whose server the extension starts itself, nor with <see cref="XamlRuntime"/>.
		/// </summary>
		public IReadOnlyDictionary<string, string>? Environment { get; init; }

		/// <summary>Tell the server the editor accepts snippet completions (LSP's <c>completionItem.snippetSupport</c>).</summary>
		public bool SupportsCompletionSnippets { get; init; }

		/// <summary>
		/// LSP requests the server sends its client (such as <c>razor/updateHtml</c>) that the extension answers: the IDE
		/// passes them to the <see cref="ILanguageServerClient"/> given with the registration.
		/// </summary>
		public IReadOnlyList<string>? ClientRequests { get; init; }

		/// <summary>LSP notifications from the server that the IDE also passes to the registration's <see cref="ILanguageServerClient"/>.</summary>
		public IReadOnlyList<string>? ClientNotifications { get; init; }

		/// <summary>
		/// What the server does beside the main language server of its files, for a linter or formatter that runs alongside
		/// it (as Ruff does beside a Python type checker); null, the default, for the main server, which a later main
		/// registration for the same extension replaces. A companion receives every change of the files the main server
		/// receives; with <see cref="LanguageServerCompanionFeatures.Diagnostics"/> and
		/// <see cref="LanguageServerCompanionFeatures.CodeActions"/> its diagnostics and code actions are shown with the main
		/// server's, and with <see cref="LanguageServerCompanionFeatures.Formatting"/> it formats the files instead of the main
		/// server. A later companion registration with the same executable and arguments replaces an earlier one. Files with
		/// no main server are served by their first companion alone, with all its features. Not with <see cref="XamlRuntime"/>.
		/// </summary>
		public LanguageServerCompanionFeatures? CompanionFeatures { get; init; }

		internal bool HasClientMethods => ClientRequests is { Count: > 0 } || ClientNotifications is { Count: > 0 };

		internal void Validate()
		{
			if (StartsInWorkspace && WorkingDirectory != null)
				throw new ArgumentException("A language server starts either in its workspace or in a working directory, not both.");
			if (EnvironmentVariablesToRemove != null && EnvironmentVariablesToRemove.Any(string.IsNullOrWhiteSpace))
				throw new ArgumentException("An environment variable name cannot be empty.");
			if (Environment is { Count: > 0 }) {
				foreach (var (name, value) in Environment) {
					if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['=', '\0']) >= 0)
						throw new ArgumentException("An environment variable name cannot be empty or contain an equals sign: " + name);
					if (value == null)
						throw new ArgumentException("The environment variable " + name + " needs a value; EnvironmentVariablesToRemove removes one.");
				}
				if (PipeName != null)
					throw new ArgumentException("A language server reached through a pipe is not started by the IDE and takes no environment.");
				if (XamlRuntime != null)
					throw new ArgumentException("A XAML server takes no environment.");
			}
			if ((ClientRequests != null && ClientRequests.Any(string.IsNullOrWhiteSpace)) || (ClientNotifications != null && ClientNotifications.Any(string.IsNullOrWhiteSpace)))
				throw new ArgumentException("A client method name cannot be empty.");
			if (XamlRuntime != null) {
				if (string.IsNullOrWhiteSpace(XamlRuntime))
					throw new ArgumentException("A XAML server's runtime cannot be empty.");
				if (Extensions == null || Extensions.Count != 1 || !string.Equals(Extensions[0], ".xaml", StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("A XAML server serves just \".xaml\".");
				if (PipeName != null)
					throw new ArgumentException("A XAML server is a program the IDE starts, not a pipe.");
			}
			if (WorkingDirectory != null && !System.IO.Path.IsPathFullyQualified(WorkingDirectory))
				throw new ArgumentException("A language server's working directory must be a full path: " + WorkingDirectory);
			RequireJsonObject(InitializationOptions, "initialization options");
			RequireJsonObject(Settings, "settings");
			if (string.IsNullOrWhiteSpace(LanguageId))
				throw new ArgumentException("A language server needs a language id.");
			if (Extensions == null || Extensions.Count == 0 || Extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A language server needs file name extensions that start with a dot, such as \".blp\".");
			if (FileNamePatterns != null && FileNamePatterns.Any(string.IsNullOrWhiteSpace))
				throw new ArgumentException("A file name pattern cannot be empty.");
			if (XamlRuntime != null && FileNamePatterns is { Count: > 0 })
				throw new ArgumentException("A XAML server serves just \".xaml\", without file name patterns.");
			if (PipeName != null) {
				if (string.IsNullOrWhiteSpace(PipeName) || !string.IsNullOrEmpty(Executable))
					throw new ArgumentException("A language server reached through a pipe has a pipe name and no executable.");
			} else if (string.IsNullOrWhiteSpace(Executable) || !System.IO.Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("A language server's executable must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("A language server's arguments cannot be null.");
			if (CompanionFeatures != null) {
				if (XamlRuntime != null)
					throw new ArgumentException("A XAML server cannot be a companion.");
				if ((CompanionFeatures.Value & ~LanguageServerCompanionFeatures.All) != 0)
					throw new ArgumentException("Unknown companion features: " + CompanionFeatures.Value);
			}
		}

		internal static void RequireJsonObject(string? json, string what)
		{
			if (json == null)
				return;
			try {
				using var document = System.Text.Json.JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
					throw new ArgumentException("A language server's " + what + " must be a JSON object.");
			} catch (System.Text.Json.JsonException ex) {
				throw new ArgumentException("A language server's " + what + " are not JSON: " + ex.Message);
			}
		}
	}

	/// <summary>What a companion language server (<see cref="LanguageServerRegistration.CompanionFeatures"/>) contributes.</summary>
	[Flags]
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum LanguageServerCompanionFeatures
	{
		/// <summary>It only receives the documents, for a server that acts on them itself.</summary>
		None = 0,
		/// <summary>Its diagnostics are shown with the main server's.</summary>
		Diagnostics = 1,
		/// <summary>Its code actions (quick fixes) are offered with the main server's.</summary>
		CodeActions = 2,
		/// <summary>It formats the documents instead of the main server.</summary>
		Formatting = 4,
		/// <summary>All of the above.</summary>
		All = Diagnostics | CodeActions | Formatting,
	}

	/// <summary>
	/// Answers what a language server asks its client beyond what the IDE answers itself: the registration's
	/// <see cref="LanguageServerRegistration.ClientRequests"/> and <see cref="LanguageServerRegistration.ClientNotifications"/>.
	/// Parameters and results are JSON text.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface ILanguageServerClient
	{
		/// <summary>Answers a request: the result as JSON (<c>null</c> for a JSON null), or null for no result.</summary>
		Task<string?> HandleRequestAsync(string method, string parametersJson, CancellationToken cancellationToken);

		/// <summary>Receives a notification.</summary>
		void HandleNotification(string method, string parametersJson);
	}

	/// <summary>How serious a <see cref="DocumentDiagnostic"/> is; it picks the Error List category and the squiggle.</summary>
	public enum DiagnosticSeverity
	{
		Error,
		Warning,
		Information,
		Hint,
	}

	/// <summary>
	/// A problem an extension found in a file, as VS's <c>DocumentDiagnostic</c>: the IDE lists it in the Error List and
	/// underlines it in an open editor.
	/// </summary>
	/// <param name="FilePath">The file's full path.</param>
	/// <param name="Line">The zero-based line.</param>
	/// <param name="Column">The zero-based column (in UTF-16 code units).</param>
	/// <param name="Message">What is wrong.</param>
	public sealed record DocumentDiagnostic(string FilePath, int Line, int Column, string Message)
	{
		/// <summary>An identifier of the rule, such as <c>MD001</c>, shown before the message.</summary>
		public string? ErrorCode { get; init; }

		/// <summary>How serious it is; <see cref="DiagnosticSeverity.Warning"/> unless set.</summary>
		public DiagnosticSeverity Severity { get; init; } = DiagnosticSeverity.Warning;

		/// <summary>The tool that found it, such as <c>markdownlint</c>.</summary>
		public string? ProviderName { get; init; }

		/// <summary>
		/// An absolute http or https address explaining the problem; the Error List's Open Help Link command opens it.
		/// </summary>
		public string? HelpLink { get; init; }

		/// <summary>A diagnostic at a range of a document snapshot, as VS's <c>DocumentDiagnostic(TextRange, string)</c>.</summary>
		public static DocumentDiagnostic Create(OpenDevelop.Extensibility.Editor.TextDocumentSnapshot document, OpenDevelop.Extensibility.Editor.TextRange range, string message)
		{
			ArgumentNullException.ThrowIfNull(document);
			string text = document.Text;
			int offset = Math.Clamp(range.Start, 0, text.Length);
			int line = 0, lineStart = 0;
			for (int i = 0; i < offset; i++) {
				if (text[i] == '\n') {
					line++;
					lineStart = i + 1;
				} else if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')) {
					line++;
					lineStart = i + 1;
				}
			}
			return new DocumentDiagnostic(document.FilePath, line, offset - lineStart, message);
		}

		internal void Validate()
		{
			if (string.IsNullOrWhiteSpace(FilePath) || !System.IO.Path.IsPathFullyQualified(FilePath))
				throw new ArgumentException("A diagnostic needs a file's full path: " + FilePath);
			if (Line < 0 || Column < 0)
				throw new ArgumentException("A diagnostic's line and column are zero-based and cannot be negative.");
			if (Message == null)
				throw new ArgumentException("A diagnostic needs a message.");
			if (HelpLink != null && !(Uri.TryCreate(HelpLink, UriKind.Absolute, out var link) && (link.Scheme == Uri.UriSchemeHttp || link.Scheme == Uri.UriSchemeHttps)))
				throw new ArgumentException("A diagnostic's help link must be an absolute http or https address: " + HelpLink);
		}
	}

	/// <summary>
	/// Shows an extension's diagnostics, as VS's <c>DiagnosticsReporter</c>. Diagnostics reported for a file are added to
	/// the ones the reporter already shows there until <see cref="ClearDiagnosticsAsync(string, CancellationToken)"/>
	/// removes them; disposing the reporter removes all of them.
	/// </summary>
	public sealed class DiagnosticsReporter : IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly string name;
		readonly Dictionary<string, List<DocumentDiagnostic>> byFile = new(StringComparer.Ordinal);
		readonly SemaphoreSlim gate = new(1, 1);
		bool disposed;

		internal DiagnosticsReporter(OpenDevelopExtensibility extensibility, string name)
		{
			this.extensibility = extensibility;
			this.name = name;
		}

		/// <summary>Adds diagnostics to the ones this reporter shows for their files.</summary>
		public async Task ReportDiagnosticsAsync(IEnumerable<DocumentDiagnostic> diagnostics, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(diagnostics);
			var items = diagnostics.ToList();
			foreach (var item in items) {
				if (item == null)
					throw new ArgumentException("A diagnostic cannot be null.");
				item.Validate();
			}
			await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				ObjectDisposedException.ThrowIf(disposed, this);
				foreach (var file in items.GroupBy(d => d.FilePath, StringComparer.Ordinal)) {
					var next = byFile.TryGetValue(file.Key, out var shown) ? shown.Concat(file).ToList() : file.ToList();
					await extensibility.Host.SetDiagnosticsAsync(name, file.Key, next, cancellationToken).ConfigureAwait(false);
					byFile[file.Key] = next;
				}
			} finally {
				gate.Release();
			}
		}

		/// <summary>Adds one diagnostic to the ones this reporter shows for its file.</summary>
		public Task ReportDiagnosticAsync(DocumentDiagnostic diagnostic, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(diagnostic);
			return ReportDiagnosticsAsync(new[] { diagnostic }, cancellationToken);
		}

		/// <summary>Removes the diagnostics this reporter shows for a file.</summary>
		public async Task ClearDiagnosticsAsync(string filePath, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(filePath);
			await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				ObjectDisposedException.ThrowIf(disposed, this);
				await extensibility.Host.SetDiagnosticsAsync(name, filePath, Array.Empty<DocumentDiagnostic>(), cancellationToken).ConfigureAwait(false);
				byFile.Remove(filePath);
			} finally {
				gate.Release();
			}
		}

		/// <summary>Removes the diagnostics this reporter shows for a document.</summary>
		public Task ClearDiagnosticsAsync(OpenDevelop.Extensibility.Editor.TextDocumentSnapshot document, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(document);
			return ClearDiagnosticsAsync(document.FilePath, cancellationToken);
		}

		/// <summary>Removes every diagnostic this reporter shows.</summary>
		public async Task ClearDiagnosticsAsync(CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				ObjectDisposedException.ThrowIf(disposed, this);
				await ClearAllAsync(cancellationToken).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
		}

		async Task ClearAllAsync(CancellationToken cancellationToken)
		{
			foreach (string file in byFile.Keys.ToList()) {
				await extensibility.Host.SetDiagnosticsAsync(name, file, Array.Empty<DocumentDiagnostic>(), cancellationToken).ConfigureAwait(false);
				byFile.Remove(file);
			}
		}

		/// <summary>Removes every diagnostic this reporter shows; the reporter cannot be used afterwards.</summary>
		public void Dispose()
		{
			_ = DisposeCoreAsync();
		}

		async Task DisposeCoreAsync()
		{
			await gate.WaitAsync().ConfigureAwait(false);
			try {
				if (disposed)
					return;
				disposed = true;
				await ClearAllAsync(CancellationToken.None).ConfigureAwait(false);
			} catch (Exception ex) {
				extensibility.Host.ReportError(ex);
			} finally {
				gate.Release();
			}
		}
	}

	/// <summary>Language features the extension provides to the IDE's editors.</summary>
	public sealed class LanguagesExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal LanguagesExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// Starts serving files with the registration's extensions from its language server, for the rest of the IDE session
		/// (typically from a <c>RunAtStartup</c> command, after finding the server program). A later registration for the
		/// same extension replaces it. Declare the extensions as a <c>FileType</c> with <c>UsesLanguageServer</c> so the
		/// editor asks the server for completion and the outline.
		/// </summary>
		public Task RegisterLanguageServerAsync(LanguageServerRegistration registration, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(registration);
			registration.Validate();
			cancellationToken.ThrowIfCancellationRequested();
			if (registration.HasClientMethods)
				throw new ArgumentException("A language server with client requests or notifications needs an ILanguageServerClient to answer them.");
			return extensibility.Host.RegisterLanguageServerAsync(registration, cancellationToken);
		}

		/// <summary>
		/// As <see cref="RegisterLanguageServerAsync(LanguageServerRegistration, CancellationToken)"/>, and passes the server's
		/// <see cref="LanguageServerRegistration.ClientRequests"/> and <see cref="LanguageServerRegistration.ClientNotifications"/>
		/// to <paramref name="client"/>.
		/// </summary>
		public Task RegisterLanguageServerAsync(LanguageServerRegistration registration, ILanguageServerClient client, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(registration);
			ArgumentNullException.ThrowIfNull(client);
			registration.Validate();
			if (!registration.HasClientMethods)
				throw new ArgumentException("A language server client needs the requests or notifications it answers.");
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RegisterLanguageServerAsync(registration, client, cancellationToken);
		}

		/// <summary>
		/// Replaces the <see cref="LanguageServerRegistration.Settings"/> of the language servers registered for
		/// <paramref name="languageId"/> (a JSON object of sections), and tells the running ones in LSP's
		/// <c>workspace/didChangeConfiguration</c>; servers started later get the new settings. Call it when the user changes
		/// an option the settings come from.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(languageId))
				throw new ArgumentException("A language server needs a language id.", nameof(languageId));
			ArgumentNullException.ThrowIfNull(settings);
			LanguageServerRegistration.RequireJsonObject(settings, "settings");
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetLanguageServerSettingsAsync(languageId, settings, cancellationToken);
		}

		/// <summary>
		/// Sends an LSP request (<paramref name="method"/>, such as <c>textDocument/completion</c>, with
		/// <paramref name="parametersJson"/>) to the language server that serves <paramref name="filePath"/>'s extension,
		/// about that file with the content <paramref name="text"/>: the IDE opens or updates the document in the server
		/// first. The file need not exist or be open in an editor (a generated projection, say). Returns the result as JSON
		/// (<c>null</c> for a JSON null), or null when no server serves the file or it gave no result.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<string?> SendDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken)
		{
			RequireFullPath(filePath);
			ArgumentNullException.ThrowIfNull(text);
			if (string.IsNullOrWhiteSpace(method))
				throw new ArgumentException("An LSP request needs a method.", nameof(method));
			RequireJson(parametersJson, nameof(parametersJson));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SendLanguageServerDocumentRequestAsync(filePath, text, method, parametersJson, cancellationToken);
		}

		/// <summary>Closes a document <see cref="SendDocumentRequestAsync"/> opened in its language server.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task CloseServerDocumentAsync(string filePath, CancellationToken cancellationToken)
		{
			RequireFullPath(filePath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.CloseLanguageServerDocumentAsync(filePath, cancellationToken);
		}

		/// <summary>
		/// Passes <paramref name="sink"/> (method, parameters as JSON) the notifications, such as
		/// <c>textDocument/publishDiagnostics</c>, of the language servers that serve files with <paramref name="extension"/>
		/// and that this extension sent a <see cref="SendDocumentRequestAsync"/>. Diagnostics for an older version of a
		/// document than the one last sent are left out. Dispose the result to stop.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<IDisposable> SubscribeServerNotificationsAsync(string extension, Action<string, string> sink, CancellationToken cancellationToken)
		{
			if (extension == null || !LanguageServerRegistrationExtension.IsMatch(extension))
				throw new ArgumentException("An extension starts with a dot, such as \".html\".", nameof(extension));
			ArgumentNullException.ThrowIfNull(sink);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SubscribeLanguageServerNotificationsAsync(extension, sink, cancellationToken);
		}

		/// <summary>
		/// Shows diagnostics in LSP's <c>textDocument/publishDiagnostics</c> form (<paramref name="publishDiagnosticsJson"/>)
		/// for <paramref name="filePath"/> along with those of the language server that serves it, as if that server had
		/// published them (an embedded language's, say); a later call replaces them, and null clears them.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task SetServerDiagnosticsAsync(string filePath, string? publishDiagnosticsJson, CancellationToken cancellationToken)
		{
			RequireFullPath(filePath);
			if (publishDiagnosticsJson != null)
				RequireJson(publishDiagnosticsJson, nameof(publishDiagnosticsJson));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetLanguageServerDiagnosticsAsync(filePath, publishDiagnosticsJson, cancellationToken);
		}

		/// <summary>
		/// Shows the IDE's OpenLens indicators (references, implementations and the like, answered by the file's language
		/// service or server) above the declarations in files with <paramref name="extension"/>, for the rest of the IDE
		/// session. <paramref name="providerId"/> names them in the editor options, where the user can turn them off.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(providerId) || providerId.Contains(','))
				throw new ArgumentException("A lens provider id is a name without commas, such as \"FSharp\".", nameof(providerId));
			if (extension == null || !LanguageServerRegistrationExtension.IsMatch(extension))
				throw new ArgumentException("An extension starts with a dot, such as \".fs\".", nameof(extension));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowLanguageServiceLensesAsync(providerId, extension, cancellationToken);
		}

		static readonly Regex LanguageServerRegistrationExtension = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		static void RequireFullPath(string filePath)
		{
			if (string.IsNullOrWhiteSpace(filePath) || !System.IO.Path.IsPathFullyQualified(filePath))
				throw new ArgumentException("A full file path is required: " + filePath, nameof(filePath));
		}

		static void RequireJson(string json, string name)
		{
			ArgumentNullException.ThrowIfNull(json, name);
			try {
				using var document = System.Text.Json.JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
					throw new ArgumentException("LSP parameters must be a JSON object.", name);
			} catch (System.Text.Json.JsonException ex) {
				throw new ArgumentException("LSP parameters are not JSON: " + ex.Message, name);
			}
		}

		/// <summary>
		/// A reporter that shows this extension's diagnostics in the Error List and the editors, as VS's
		/// <c>GetDiagnosticsReporter</c>. <paramref name="name"/> tells this reporter's diagnostics apart from others'.
		/// </summary>
		public DiagnosticsReporter GetDiagnosticsReporter(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("A diagnostics reporter needs a name.", nameof(name));
			return new DiagnosticsReporter(extensibility, name);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Languages;

	public static class LanguagesExtensibilityExtensions
	{
		/// <summary>The languages area of the IDE API.</summary>
		public static LanguagesExtensibility Languages(this OpenDevelopExtensibility extensibility)
		{
			ArgumentNullException.ThrowIfNull(extensibility);
			return new LanguagesExtensibility(extensibility);
		}
	}
}
