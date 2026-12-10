using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// State an extension keeps between IDE sessions, as VisualStudio.Extensibility's <c>ConfigurationExtensibility</c>: a
	/// value of any JSON-serializable type, stored under a key in the IDE's settings (not shown on an options page).
	/// </summary>
	public sealed class ConfigurationExtensibility
	{
		/// <summary>The prefix of a persisted state's setting id, so it never meets an options page setting.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public const string SettingIdPrefix = "persistedState.";

		readonly OpenDevelopExtensibility extensibility;

		internal ConfigurationExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>The state stored under <typeparamref name="T"/>'s full name, or default when none is.</summary>
		public Task<T?> GetPersistedStateAsync<T>(CancellationToken cancellationToken) => GetPersistedStateAsync<T>(KeyOf<T>(), cancellationToken);

		/// <summary>The state stored under <paramref name="key"/>, or default when none is (or it no longer reads as <typeparamref name="T"/>).</summary>
		public async Task<T?> GetPersistedStateAsync<T>(string key, CancellationToken cancellationToken)
		{
			CheckKey(key);
			cancellationToken.ThrowIfCancellationRequested();
			string? json = await extensibility.Host.ReadSettingAsync(SettingIdPrefix + key, cancellationToken).ConfigureAwait(false);
			if (string.IsNullOrEmpty(json))
				return default;
			try {
				return JsonSerializer.Deserialize<T>(json);
			} catch (JsonException) {
				// Written by an older version of the extension in another shape: as if nothing were stored.
				return default;
			}
		}

		/// <summary>Stores <paramref name="state"/> under <typeparamref name="T"/>'s full name.</summary>
		public Task WritePersistedStateAsync<T>(T state, CancellationToken cancellationToken) => WritePersistedStateAsync(KeyOf<T>(), state, cancellationToken);

		/// <summary>Stores <paramref name="state"/> (as JSON) under <paramref name="key"/>, replacing what was there.</summary>
		public Task WritePersistedStateAsync<T>(string key, T state, CancellationToken cancellationToken)
		{
			CheckKey(key);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.WriteSettingAsync(SettingIdPrefix + key, JsonSerializer.Serialize(state), cancellationToken);
		}

		static string KeyOf<T>() => typeof(T).FullName ?? typeof(T).Name;

		static void CheckKey(string key)
		{
			if (string.IsNullOrWhiteSpace(key))
				throw new ArgumentException("A key is required.", nameof(key));
		}
	}

	public static class ConfigurationExtensibilityExtensions
	{
		/// <summary>The persisted state area of the IDE API, as VisualStudio.Extensibility's <c>Configuration()</c>.</summary>
		public static ConfigurationExtensibility Configuration(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new ConfigurationExtensibility(extensibility);
		}
	}
}
