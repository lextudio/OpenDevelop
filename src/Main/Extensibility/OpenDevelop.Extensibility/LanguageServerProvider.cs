using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Editor;

namespace OpenDevelop.Extensibility.Languages
{
	/// <summary>Whether a <see cref="LanguageServerProvider"/> serves its documents, as VisualStudio.Extensibility's <c>LanguageServerEnablementState</c>.</summary>
	public enum LanguageServerEnablementState
	{
		Enabled,
		Disabled,
	}

	/// <summary>How starting a server session went, as VisualStudio.Extensibility's <c>ServerInitializationResult</c>.</summary>
	public enum ServerInitializationResult
	{
		Succeeded,
		Failed,
	}

	/// <summary>Why a server session could not start, as VisualStudio.Extensibility's <c>LanguageServerInitializationFailureInfo</c>.</summary>
	public sealed class LanguageServerInitializationFailureInfo
	{
		public string? StatusMessage { get; init; }

		public Exception? Exception { get; init; }
	}

	/// <summary>Describes a <see cref="LanguageServerProvider"/>, as VisualStudio.Extensibility's <c>LanguageServerProviderConfiguration</c>.</summary>
	public sealed class LanguageServerProviderConfiguration
	{
		/// <param name="serverName">The server's name, shown in messages about it.</param>
		/// <param name="documentFilters">
		/// The documents the server serves; OpenDevelop serves files by name extension, so the filters must name extensions
		/// (a glob such as <c>**/*.rs</c>, or <see cref="DocumentFilter.FromDocumentType"/>); other globs are ignored.
		/// </param>
		public LanguageServerProviderConfiguration(string serverName, IEnumerable<DocumentFilter> documentFilters)
		{
			ServerName = string.IsNullOrWhiteSpace(serverName) ? throw new ArgumentException("A language server needs a name.", nameof(serverName)) : serverName;
			DocumentFilters = (documentFilters ?? throw new ArgumentNullException(nameof(documentFilters))).ToArray();
		}

		public string ServerName { get; }

		public IReadOnlyList<DocumentFilter> DocumentFilters { get; }

		/// <summary>
		/// The LSP language id the IDE sends with each document, such as <c>rust</c>; by default the first extension
		/// without its dot. An OpenDevelop addition: VS takes it from the document's content type.
		/// </summary>
		public string? LanguageId { get; init; }

		/// <summary>
		/// The file name extensions the filters name, with their dot: a file type's, or a glob's that matches by extension
		/// alone (<c>**/*.rs</c>, <c>*.rs</c>). Other globs name no extension.
		/// </summary>
		public IReadOnlyList<string> Extensions => DocumentFilters
			.SelectMany(f => f.GlobExtension is { } extension ? new[] { extension } : f.Extensions)
			.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	/// <summary>
	/// A language server the extension runs itself, as VisualStudio.Extensibility's <c>LanguageServerProvider</c>: mark the
	/// class with [Contribution]. When the IDE needs the server for one of its documents it asks
	/// <see cref="CreateServerConnectionAsync"/> for a connection and speaks LSP over it, through its own client
	/// (completion, hover, diagnostics, formatting, outline and navigation). The connection reaches the IDE through a local
	/// pipe, so the provider works the same in process and in the extension's add-in host process.
	/// </summary>
	public abstract class LanguageServerProvider : ExtensionPart
	{
		public abstract LanguageServerProviderConfiguration LanguageServerProviderConfiguration { get; }

		/// <summary>
		/// Whether the server serves its documents. It is read when the provider starts (at IDE startup); a provider that
		/// is disabled then stays unregistered for the session.
		/// </summary>
		public LanguageServerEnablementState Enabled { get; set; } = LanguageServerEnablementState.Enabled;

		/// <summary>A connection to a new server session, or null when the server cannot be started.</summary>
		public abstract Task<IDuplexPipe?> CreateServerConnectionAsync(CancellationToken cancellationToken);

		/// <summary>
		/// Told whether a server session started: <see cref="ServerInitializationResult.Succeeded"/> once its connection is
		/// handed to the IDE, <see cref="ServerInitializationResult.Failed"/> when <see cref="CreateServerConnectionAsync"/>
		/// returned null or threw.
		/// </summary>
		public virtual Task OnServerInitializationResultAsync(ServerInitializationResult serverInitializationResult, LanguageServerInitializationFailureInfo? initializationFailureInfo, CancellationToken cancellationToken)
			=> Task.CompletedTask;

		/// <summary>
		/// Registers the provider's documents with the IDE and serves a pipe whose each connection is one server session
		/// relayed to <see cref="CreateServerConnectionAsync"/>, until the returned object is disposed.
		/// </summary>
		internal static async Task<IDisposable> StartAsync(LanguageServerProvider provider, CancellationToken cancellationToken)
		{
			LanguageServerProviderConfiguration configuration = provider.LanguageServerProviderConfiguration
				?? throw new InvalidOperationException(provider.GetType().FullName + ".LanguageServerProviderConfiguration returned null.");
			if (provider.Enabled == LanguageServerEnablementState.Disabled)
				return new Relay(provider, null);
			IReadOnlyList<string> extensions = configuration.Extensions;
			if (extensions.Count == 0)
				throw new InvalidOperationException(provider.GetType().FullName + ": its document filters name no file name extensions.");
			string languageId = string.IsNullOrWhiteSpace(configuration.LanguageId) ? extensions[0].TrimStart('.').ToLowerInvariant() : configuration.LanguageId;
			// Short: on Unix the name becomes a socket path, which is limited to about 100 characters.
			var relay = new Relay(provider, "odlsp" + Guid.NewGuid().ToString("N")[..16]);
			try {
				var registration = new LanguageServerRegistration(languageId, extensions, string.Empty, Array.Empty<string>()) { PipeName = relay.PipeName };
				registration.Validate();
				relay.Start();
				await provider.Extensibility.Host.RegisterLanguageServerAsync(registration, cancellationToken).ConfigureAwait(false);
			} catch {
				relay.Dispose();
				throw;
			}
			return relay;
		}

		sealed class Relay : IDisposable
		{
			readonly LanguageServerProvider provider;
			readonly CancellationTokenSource stop = new();

			public Relay(LanguageServerProvider provider, string? pipeName)
			{
				this.provider = provider;
				PipeName = pipeName;
			}

			public string? PipeName { get; }

			public void Start() => _ = AcceptAsync();

			async Task AcceptAsync()
			{
				CancellationToken token = stop.Token;
				while (!token.IsCancellationRequested) {
					var server = new NamedPipeServerStream(PipeName!, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
						PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
					try {
						await server.WaitForConnectionAsync(token).ConfigureAwait(false);
					} catch {
						server.Dispose();
						if (token.IsCancellationRequested)
							return;
						continue;
					}
					// Each connection is one server session; the next one may arrive while it runs (a restarted client).
					_ = ServeAsync(server, token);
				}
			}

			async Task ServeAsync(NamedPipeServerStream connection, CancellationToken token)
			{
				using (connection) {
					IDuplexPipe? pipe;
					try {
						pipe = await provider.CreateServerConnectionAsync(token).ConfigureAwait(false);
					} catch (Exception ex) when (!token.IsCancellationRequested) {
						await ReportAsync(ServerInitializationResult.Failed, new LanguageServerInitializationFailureInfo { StatusMessage = ex.Message, Exception = ex }, token).ConfigureAwait(false);
						return;
					}
					if (pipe == null) {
						await ReportAsync(ServerInitializationResult.Failed, new LanguageServerInitializationFailureInfo { StatusMessage = "The provider returned no connection." }, token).ConfigureAwait(false);
						return;
					}
					await ReportAsync(ServerInitializationResult.Succeeded, null, token).ConfigureAwait(false);
					Stream toServer = pipe.Output.AsStream();
					Stream fromServer = pipe.Input.AsStream();
					try {
						// Either side closing ends the session: the other copy is cancelled and both ends are closed.
						using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
						Task up = connection.CopyToAsync(toServer, session.Token);
						Task down = fromServer.CopyToAsync(connection, session.Token);
						await Task.WhenAny(up, down).ConfigureAwait(false);
						session.Cancel();
						try {
							await Task.WhenAll(up, down).ConfigureAwait(false);
						} catch {
							// The cancelled copy, or a broken pipe: the session is over either way.
						}
					} finally {
						await toServer.DisposeAsync().ConfigureAwait(false);
						await fromServer.DisposeAsync().ConfigureAwait(false);
					}
				}
			}

			async Task ReportAsync(ServerInitializationResult result, LanguageServerInitializationFailureInfo? failure, CancellationToken token)
			{
				try {
					await provider.OnServerInitializationResultAsync(result, failure, token).ConfigureAwait(false);
				} catch (Exception ex) when (!token.IsCancellationRequested) {
					provider.Extensibility.Host.ReportError(ex);
				}
			}

			public void Dispose() => stop.Cancel();
		}
	}
}
