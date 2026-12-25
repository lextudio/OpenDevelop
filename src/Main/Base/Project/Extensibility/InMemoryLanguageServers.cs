#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Nerdbank.Streams;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Connects the IDE to the <see cref="LanguageServerProvider"/>s of extensions in memory, for a platform whose .NET has no named pipes
	/// (iOS) and whose extensions all run in the IDE's process. A desktop goes through the pipe that the provider serves.
	/// </summary>
	public static class InMemoryLanguageServers
	{
		static readonly ConcurrentDictionary<string, LanguageServerProvider> providers = new();

		/// <summary>Set by a launcher before the IDE starts.</summary>
		public static bool Enabled { get; set; }

		/// <summary>Registers the documents of an attached provider with the IDE until the returned object is disposed.</summary>
		internal static async Task<IDisposable> StartAsync(LanguageServerProvider provider, IExtensibilityHost host, CancellationToken cancellationToken)
		{
			var registration = new Registration("memory-" + Guid.NewGuid().ToString("N"));
			if (provider.Enabled == LanguageServerEnablementState.Disabled)
				return registration;
			var configuration = provider.LanguageServerProviderConfiguration;
			var extensions = configuration.Extensions;
			string languageId = string.IsNullOrWhiteSpace(configuration.LanguageId) ? extensions[0].TrimStart('.').ToLowerInvariant() : configuration.LanguageId;
			providers[registration.Name] = provider;
			try {
				await host.RegisterLanguageServerAsync(new LanguageServerRegistration(languageId, extensions, "", []) { PipeName = registration.Name }, cancellationToken).ConfigureAwait(false);
			} catch {
				registration.Dispose();
				throw;
			}
			return registration;
		}

		/// <summary>A new server session, in place of a connection to the pipe of that name.</summary>
		internal static async Task<Stream> ConnectAsync(string pipeName, IExtensibilityHost host, CancellationToken cancellationToken)
		{
			if (!providers.TryGetValue(pipeName, out var provider))
				throw new IOException("The language server's provider is gone.");
			IDuplexPipe? connection = null;
			LanguageServerInitializationFailureInfo? failure = null;
			try {
				connection = await provider.CreateServerConnectionAsync(cancellationToken).ConfigureAwait(false);
				if (connection == null)
					failure = new LanguageServerInitializationFailureInfo { StatusMessage = "The provider returned no connection." };
			} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
				failure = new LanguageServerInitializationFailureInfo { StatusMessage = ex.Message, Exception = ex };
			}
			try {
				await provider.OnServerInitializationResultAsync(failure == null ? ServerInitializationResult.Succeeded : ServerInitializationResult.Failed, failure, cancellationToken).ConfigureAwait(false);
			} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
				host.ReportError(ex);
			}
			return connection?.AsStream() ?? throw new IOException(failure!.StatusMessage, failure.Exception);
		}

		sealed class Registration(string name) : IDisposable
		{
			public string Name => name;
			public void Dispose() => providers.TryRemove(name, out _);
		}
	}
}
