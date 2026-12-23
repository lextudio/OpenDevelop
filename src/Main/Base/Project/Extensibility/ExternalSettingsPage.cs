using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Builds the Tools &gt; Options page of an extension's <see cref="ExternalSettingsProvider"/>: the IDE's settings page
	/// over the values the provider reports, saving the changed ones back through it.
	/// </summary>
	public static class ExternalSettingsPage
	{
		/// <summary>Reads a provider's values, in process or in its add-in host; installed at startup.</summary>
		public static Func<Type, CancellationToken, Task<IReadOnlyList<ExternalSettingValue>>> ReadFactory { get; set; }

		/// <summary>Stores changed values through a provider and returns those it refused; installed at startup.</summary>
		public static Func<Type, IReadOnlyDictionary<string, string>, CancellationToken, Task<IReadOnlyList<ExternalSettingWriteResult>>> WriteFactory { get; set; }

		/// <summary>Runs an item action of a provider's list setting on one item (a one-item list in stored form), in process
		/// or in its add-in host; installed at startup.</summary>
		public static Func<Type, string, int, string, Task> ItemActionFactory { get; set; }

		/// <summary>Whether an item action of a provider's list setting is available for one item; installed at startup.</summary>
		public static Func<Type, string, int, string, Task<bool>> ItemActionEnabledFactory { get; set; }

		/// <summary>The page of the provider <paramref name="providerType"/>, its settings described by <paramref name="settingsJson"/>.</summary>
		public static ExtensionSettingsPanel Create(string settingsJson, Type providerType, string backingStore = null)
		{
			ExtensionSettingsPanel panel = Create(settingsJson, providerType, message => SD.MessageService.ShowWarning(message));
			OfferBackingStore(panel, providerType, backingStore, message => SD.MessageService.ShowWarning(message));
			return panel;
		}

		/// <summary>Opens a provider's backing store, in process or in its add-in host; installed at startup.</summary>
		public static Func<Type, Task> OpenBackingStoreFactory { get; set; }

		/// <summary>Adds the page's "Open <paramref name="backingStore"/>" button when the provider can open its store (a name is given).</summary>
		public static void OfferBackingStore(ExtensionSettingsPanel panel, Type providerType, string backingStore, Action<string> warn)
		{
			if (panel == null)
				throw new ArgumentNullException(nameof(panel));
			if (string.IsNullOrEmpty(backingStore) || OpenBackingStoreFactory is not { } open)
				return;
			panel.AddPageButton("Open " + backingStore, async () => {
				try {
					await open(providerType);
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					warn(ex.Message);
				}
			});
		}

		/// <summary>A page that asks the provider when it is loaded and when it is saved, without blocking the UI thread.</summary>
		public static ExtensionSettingsPanel Create(string settingsJson, Type providerType, Action<string> warn)
		{
			if (providerType == null)
				throw new ArgumentNullException(nameof(providerType));
			var read = ReadFactory ?? throw new InvalidOperationException("No external settings read factory is installed.");
			var write = WriteFactory ?? throw new InvalidOperationException("No external settings write factory is installed.");
			var values = new Dictionary<string, ExternalSettingValue>(StringComparer.Ordinal);
			ExtensionSettingsPanel panel = null;
			panel = new ExtensionSettingsPanel(settingsJson,
				id => values.TryGetValue(id, out var value) ? value.Value : null,
				async changed => {
					IReadOnlyList<ExternalSettingWriteResult> refused;
					try {
						refused = await write(providerType, changed, CancellationToken.None);
					} catch (Exception ex) when (ex is not OperationCanceledException) {
						return new[] { ex.Message };
					}
					var problems = (refused ?? Array.Empty<ExternalSettingWriteResult>()).Where(r => r != null).ToList();
					// What was stored is what the provider now holds.
					foreach (var pair in changed) {
						if (!problems.Any(p => p.Id == pair.Key) && values.TryGetValue(pair.Key, out var old))
							values[pair.Key] = old with { Value = pair.Value };
					}
					return problems.Select(p => Describe(panel, p)).ToArray();
				},
				warn);
			if (ItemActionFactory is { } itemAction)
				panel.RunItemAction = (settingId, index, item) => itemAction(providerType, settingId, index, item);
			if (ItemActionEnabledFactory is { } itemActionEnabled)
				panel.ItemActionEnabled = (settingId, index, item) => itemActionEnabled(providerType, settingId, index, item);
			var page = new OpenPage(providerType, new WeakReference<ExtensionSettingsPanel>(panel), values);
			lock (openPages)
				openPages.Add(page);
			panel.ReadExternalValues = cancellationToken => Load(page, panel, read, cancellationToken);
			return panel;
		}

		static async Task Load(OpenPage page, ExtensionSettingsPanel panel, Func<Type, CancellationToken, Task<IReadOnlyList<ExternalSettingValue>>> read, CancellationToken cancellationToken)
		{
			page.Loaded = false;
			page.ChangedWhileLoading = false;
			IReadOnlyList<ExternalSettingValue> fresh = null;
			string providerError = null;
			try {
				fresh = await read(page.ProviderType, cancellationToken);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				providerError = ex.Message;
			}
			page.Values.Clear();
			foreach (ExternalSettingValue value in fresh ?? Array.Empty<ExternalSettingValue>())
				page.Values[value.Id] = value;
			SetChoices(panel, page.Values);
			panel.ShowValues();
			ShowState(panel, page.Values, providerError);
			page.Loaded = true;
			if (page.ChangedWhileLoading)
				Refresh(page.ProviderType).FireAndForget();
		}

		/// <summary>The entries each enum setting's GetEnumValues callback gave.</summary>
		static void SetChoices(ExtensionSettingsPanel panel, Dictionary<string, ExternalSettingValue> values)
		{
			foreach (ExternalSettingValue value in values.Values) {
				if (value.Choices != null)
					panel.SetChoices(value.Id, value.Choices.Select(c => new ExtensionSettingsPanel.SettingChoice(c.Id, c.DisplayName)).ToArray());
			}
		}

		static void ShowState(ExtensionSettingsPanel panel, Dictionary<string, ExternalSettingValue> values, string providerError)
		{
			panel.ShowNotes(values.Values.Where(v => v.Id.StartsWith(ExternalSettingValue.DynamicMessagePrefix, StringComparison.Ordinal) && v.IsVisible && !string.IsNullOrEmpty(v.Value))
				.Select(v => v.Value));
			foreach (SettingDescriptionAvailability item in panel.Settings.Select(s => Availability(s.Id, values, providerError)))
				panel.SetAvailability(item.Id, item.Visible, item.Enabled, item.Note);
		}

		sealed record OpenPage(Type ProviderType, WeakReference<ExtensionSettingsPanel> Panel, Dictionary<string, ExternalSettingValue> Values)
		{
			/// <summary>False until the page shows the provider's values.</summary>
			public bool Loaded { get; set; }

			/// <summary>The provider reported a change while the page read its values, which may be the old ones.</summary>
			public bool ChangedWhileLoading { get; set; }
		}

		static readonly List<OpenPage> openPages = new List<OpenPage>();

		/// <summary>
		/// Reads <paramref name="providerType"/>'s values again for each of its open pages, after the provider called a
		/// Notify* method. Messages and availability always follow; the editors reload only when the user has not edited
		/// the page, so pending edits are never discarded. Call on the UI thread.
		/// </summary>
		public static async Task Refresh(Type providerType)
		{
			List<(OpenPage Page, ExtensionSettingsPanel Panel)> pages;
			lock (openPages) {
				openPages.RemoveAll(p => !p.Panel.TryGetTarget(out _));
				foreach (OpenPage page in openPages.Where(p => p.ProviderType == providerType && !p.Loaded))
					page.ChangedWhileLoading = true;
				pages = openPages.Where(p => p.ProviderType == providerType && p.Loaded)
					.Select(p => (p, p.Panel.TryGetTarget(out var panel) ? panel : null)).Where(p => p.Item2 != null).ToList();
			}
			if (pages.Count == 0 || ReadFactory is not { } read)
				return;
			IReadOnlyList<ExternalSettingValue> fresh = null;
			string providerError = null;
			try {
				fresh = await read(providerType, CancellationToken.None) ?? Array.Empty<ExternalSettingValue>();
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				providerError = ex.Message;
			}
			foreach (var (page, panel) in pages) {
				if (fresh != null) {
					page.Values.Clear();
					foreach (ExternalSettingValue value in fresh)
						page.Values[value.Id] = value;
					if (!panel.HasUserChanges) {
						SetChoices(panel, page.Values);
						panel.ShowValues();
					}
				}
				ShowState(panel, page.Values, providerError);
			}
		}

		sealed record SettingDescriptionAvailability(string Id, bool Visible, bool Enabled, string Note);

		static SettingDescriptionAvailability Availability(string id, Dictionary<string, ExternalSettingValue> values, string providerError)
		{
			if (providerError != null)
				return new(id, true, false, providerError);
			if (!values.TryGetValue(id, out var value))
				return new(id, true, false, "The provider reported no value.");
			if (value.ErrorMessage != null)
				return new(id, value.IsVisible, false, value.ErrorMessage);
			return new(id, value.IsVisible, value.IsEnabled, value.IsEnabled ? null : value.DisabledMessage);
		}

		static string Describe(ExtensionSettingsPanel panel, ExternalSettingWriteResult result)
		{
			string name = panel.Settings.FirstOrDefault(s => s.Id == result.Id)?.DisplayName ?? result.Id;
			var reasons = (result.Problems ?? Array.Empty<string>()).Concat(result.ErrorMessage != null ? new[] { result.ErrorMessage } : Array.Empty<string>());
			return Core.StringParser.Parse(name) + ": " + string.Join(" ", reasons);
		}
	}
}
