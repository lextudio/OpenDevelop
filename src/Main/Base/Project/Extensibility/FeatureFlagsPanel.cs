using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Tools > Options > General > Preview Features: the feature flags (<c>OpenDevelop.Extensibility.Settings.FeatureFlag</c>) of
	/// every enabled extension, read from their manifests. A flag is stored as a Boolean setting of its name, so the page
	/// is the extension settings page over them.
	/// </summary>
	public sealed class FeatureFlagsPanel : IOptionPanel
	{
		/// <summary>Where the manifest generator lists the flags.</summary>
		public const string Path = "/SharpDevelop/FeatureFlags";

		readonly ExtensionSettingsPanel settings;
		readonly TextBlock empty;

		public FeatureFlagsPanel()
			: this(Describe(AddInTree.GetTreeNode(Path, false)?.Codons ?? Enumerable.Empty<Codon>()), json => new ExtensionSettingsPanel(json))
		{
		}

		/// <param name="settingsJson">The flags, from <see cref="Describe"/>.</param>
		/// <param name="createPage">Creates the settings page that shows them.</param>
		public FeatureFlagsPanel(string settingsJson, Func<string, ExtensionSettingsPanel> createPage)
		{
			if (settingsJson != "[]")
				settings = createPage(settingsJson);
			else
				empty = new TextBlock {
					Text = StringParser.Parse("${res:Dialog.Options.IDEOptions.PreviewFeatures.Empty}"),
					TextWrapping = TextWrapping.Wrap,
					Margin = new Thickness(8),
				};
		}

		/// <summary>The flags as the settings page's JSON, ordered by the text the user sees; one name listed twice appears once.</summary>
		public static string Describe(IEnumerable<Codon> codons) => JsonSerializer.Serialize(codons
			.GroupBy(c => c.Id, StringComparer.Ordinal).Select(g => g.First())
			.OrderBy(c => StringParser.Parse(c.Properties["text"]), StringComparer.CurrentCultureIgnoreCase)
			.Select(c => new ExtensionSettingsPanel.SettingDescription(c.Id, "Boolean", c.Properties["text"], "False") {
				Description = c.Properties.Contains("description") ? c.Properties["description"] : null,
				RequiresRestart = c.Properties["requiresRestart"] == "true" ? true : null,
			}));

		public object Owner { get; set; }

		public object Control => settings?.Control ?? empty;

		public void LoadOptions() => settings?.LoadOptions();

		public bool SaveOptions() => settings?.SaveOptions() ?? true;
	}
}
