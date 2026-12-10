using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Settings;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Hosting
{
	/// <summary>One external setting's value as the options page receives it. A dynamic message comes as an entry whose id is
	/// <see cref="DynamicMessagePrefix"/> and the message's id, its text as the value.</summary>
	/// <param name="Choices">An enum setting's entries from its GetEnumValues callback; null when its entries are fixed.</param>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ExternalSettingValue(string Id, string? Value, string? ErrorMessage, bool IsVisible, bool IsEnabled, string? DisabledMessage,
		EnumSettingEntry[]? Choices = null)
	{
		/// <summary>Starts the id of a dynamic message's entry; no setting id can start with it.</summary>
		public const string DynamicMessagePrefix = "#";
	}

	/// <summary>Why an external setting value was not stored: the messages that refused it, or the provider's error.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ExternalSettingWriteResult(string Id, string[] Problems, string? ErrorMessage);

	/// <summary>Reads and writes a provider's external settings for the options page (the extension side of the page).</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class ExternalSettingsHost
	{
		readonly ExternalSettingsProviderConfiguration configuration;
		readonly ExternalSettingsProvider provider;

		public ExternalSettingsHost(ExternalSettingsProvider provider)
		{
			this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
			configuration = provider.ExternalSettingsProviderConfiguration ?? throw new InvalidOperationException(provider.GetType() + ".ExternalSettingsProviderConfiguration returned null.");
		}

		/// <summary>Every setting's value, in declaration order; a failing setting carries its error instead.</summary>
		public async Task<ExternalSettingValue[]> ReadAsync(CancellationToken cancellationToken)
		{
			var values = new List<ExternalSettingValue>();
			string? refreshError;
			try {
				ExternalSettingOperationResult refreshed = await provider.RefreshCacheAsync(cancellationToken).ConfigureAwait(false);
				refreshError = refreshed.ErrorMessage;
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				refreshError = ex.Message;
			}
			if (refreshError != null) {
				foreach (ExternalSetting setting in ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting))
					values.Add(new ExternalSettingValue(setting.Id, null, refreshError, true, false, null));
				return values.ToArray();
			}
			foreach (ExternalSetting setting in ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting)) {
				if (setting.UnsupportedMessage != null) {
					values.Add(new ExternalSettingValue(setting.Id, null, null, true, false, setting.UnsupportedMessage));
					continue;
				}
				try {
					// Entries first: they check the value, and the page lists them.
					var (entries, entriesError) = await setting.RefreshEntriesAsync(cancellationToken).ConfigureAwait(false);
					if (entriesError != null) {
						values.Add(new ExternalSettingValue(setting.Id, null, entriesError, true, false, null));
						continue;
					}
					var (value, result, availability) = await setting.ReadAsync(cancellationToken).ConfigureAwait(false);
					values.Add(new ExternalSettingValue(setting.Id, value, result.ErrorMessage, availability.IsVisible, availability.IsEnabled, availability.DisabledMessage,
						entries?.ToArray()));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					values.Add(new ExternalSettingValue(setting.Id, null, ex.Message, true, false, null));
				}
			}
			foreach (ExternalDynamicMessage message in configuration.DynamicMessages) {
				string id = ExternalSettingValue.DynamicMessagePrefix + message.Id;
				try {
					string? text = message.GetText == null ? null : await message.GetText(cancellationToken).ConfigureAwait(false);
					values.Add(new ExternalSettingValue(id, text, null, !string.IsNullOrEmpty(text), true, null));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					values.Add(new ExternalSettingValue(id, null, ex.Message, false, true, null));
				}
			}
			return values.ToArray();
		}

		/// <summary>Raised when the provider calls one of its Notify* methods.</summary>
		public event Action? Changed {
			add => provider.Changed += value;
			remove => provider.Changed -= value;
		}

		/// <summary>Opens the provider's backing store (<see cref="ExternalSettingsProvider.OpenBackingStoreAsync"/>).</summary>
		public Task OpenBackingStoreAsync(Commands.IClientContext clientContext, CancellationToken cancellationToken)
			=> provider.OpenBackingStoreAsync(clientContext ?? throw new ArgumentNullException(nameof(clientContext)), cancellationToken);

		/// <summary>Runs item action <paramref name="actionIndex"/> of the list <paramref name="settingId"/> on the one item
		/// <paramref name="itemListText"/> holds (a one-item list as invariant text).</summary>
		public Task RunItemActionAsync(string settingId, int actionIndex, string itemListText, Commands.IClientContext clientContext, CancellationToken cancellationToken)
		{
			ExternalSetting setting = ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting).FirstOrDefault(s => s.Id == settingId)
				?? throw new ArgumentException($"{configuration.Id} has no setting {settingId}.", nameof(settingId));
			return setting.RunItemActionAsync(actionIndex, itemListText, clientContext, cancellationToken);
		}

		/// <summary>Whether item action <paramref name="actionIndex"/> of the list <paramref name="settingId"/> is available for the one
		/// item <paramref name="itemListText"/> holds; false for an unknown setting or action.</summary>
		public Task<bool> IsItemActionEnabledAsync(string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
		{
			ExternalSetting? setting = ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting).FirstOrDefault(s => s.Id == settingId);
			return setting == null ? Task.FromResult(false) : setting.IsItemActionEnabledAsync(actionIndex, itemListText, cancellationToken);
		}

		/// <summary>Stores the changed values in order; the results of those that were not stored.</summary>
		public async Task<ExternalSettingWriteResult[]> WriteAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
		{
			if (values == null)
				throw new ArgumentNullException(nameof(values));
			var failures = new List<ExternalSettingWriteResult>();
			if (values.Count == 0)
				return failures.ToArray();
			await provider.SuspendAsync(cancellationToken).ConfigureAwait(false);
			try {
				await WriteEachAsync(values, failures, cancellationToken).ConfigureAwait(false);
			} finally {
				await provider.ResumeAsync(CancellationToken.None).ConfigureAwait(false);
			}
			return failures.ToArray();
		}

		async Task WriteEachAsync(IReadOnlyDictionary<string, string> values, List<ExternalSettingWriteResult> failures, CancellationToken cancellationToken)
		{
			foreach (KeyValuePair<string, string> pair in values) {
				ExternalSetting setting = ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting).FirstOrDefault(s => s.Id == pair.Key)
					?? throw new ArgumentException($"{configuration.Id} has no setting {pair.Key}.", nameof(values));
				if (setting.UnsupportedMessage != null) {
					failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), setting.UnsupportedMessage));
					continue;
				}
				try {
					// A value is checked against the entries the callback gives now.
					var (_, entriesError) = await setting.RefreshEntriesAsync(cancellationToken).ConfigureAwait(false);
					if (entriesError != null) {
						failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), entriesError));
						continue;
					}
					var (problems, result) = await setting.WriteAsync(pair.Value ?? string.Empty, cancellationToken).ConfigureAwait(false);
					if (problems.Count > 0 || result?.IsFailure == true)
						failures.Add(new ExternalSettingWriteResult(setting.Id, problems.Select(p => p.Text).ToArray(), result?.ErrorMessage));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), ex.Message));
				}
			}
		}
	}
}
