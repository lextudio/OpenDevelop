using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The Tools &gt; Options page of an OpenDevelop.Extensibility extension: one row per <c>[Contribution]</c> setting the
	/// manifest generator listed (<c>extensionSettings</c> on the <c>OptionPanel</c> codon). It reads and writes the same
	/// stored text as <c>Settings()</c> (<see cref="SDExtensibilityHost.SettingKey"/>), formatted the same way, and needs
	/// none of the extension's code.
	/// </summary>
	public sealed class ExtensionSettingsPanel : IOptionPanel
	{
		/// <summary>One setting, as the manifest describes it.</summary>
		public sealed record SettingDescription(string Id, string Kind, string DisplayName, string Default, int? Minimum = null, int? Maximum = null, SettingChoice[] Choices = null)
		{
			/// <summary>Shown under the setting; null for none.</summary>
			public string Description { get; init; }

			/// <summary>The display names of the setting's categories, outermost first; null when it has none. The manifest
			/// lists a category's settings together, and the page heads each run with the path.</summary>
			public string[] Category { get; init; }

			/// <summary>A Decimal setting's range; null for none.</summary>
			public decimal? DecimalMinimum { get; init; }
			public decimal? DecimalMaximum { get; init; }

			/// <summary>A StringArray setting's item rules: lengths and whether items must be distinct.</summary>
			public int? MinStringLength { get; init; }
			public int? MaxStringLength { get; init; }
			public bool? UniqueItems { get; init; }

			/// <summary>A String or StringArray setting's SettingStringFormat name (its items' format for a list); null for free text.</summary>
			public string Format { get; init; }
		}

		/// <summary>One entry of an enum setting: the stored id and the shown name.</summary>
		public sealed record SettingChoice(string Id, string DisplayName);

		public const string BooleanKind = "Boolean", IntegerKind = "Integer", DecimalKind = "Decimal", StringArrayKind = "StringArray", EnumArrayKind = "EnumArray", StringKind = "String", EnumKind = "Enum";

		readonly Func<string, string> read;
		readonly Action<string, string> write;
		readonly Action<string> warn;
		readonly Grid grid = new Grid { Margin = new Thickness(8) };
		readonly Dictionary<string, (SettingDescription Setting, Control Editor)> editors = new Dictionary<string, (SettingDescription, Control)>(StringComparer.Ordinal);

		/// <summary>Uses the IDE's property service.</summary>
		public ExtensionSettingsPanel(string settingsJson)
			: this(settingsJson,
				id => SD.PropertyService.Get<string>(SDExtensibilityHost.SettingKey(id), null),
				(id, value) => SD.PropertyService.Set(SDExtensibilityHost.SettingKey(id), value),
				message => SD.MessageService.ShowWarning(message))
		{
		}

		/// <param name="settingsJson">The <c>extensionSettings</c> attribute: a JSON array of <see cref="SettingDescription"/>.</param>
		/// <param name="read">Returns the stored text of a setting id, or null.</param>
		/// <param name="write">Stores the text of a setting id.</param>
		/// <param name="warn">Tells the user why the page cannot be saved.</param>
		public ExtensionSettingsPanel(string settingsJson, Func<string, string> read, Action<string, string> write, Action<string> warn)
		{
			this.read = read ?? throw new ArgumentNullException(nameof(read));
			this.write = write ?? throw new ArgumentNullException(nameof(write));
			this.warn = warn ?? throw new ArgumentNullException(nameof(warn));
			Settings = JsonSerializer.Deserialize<SettingDescription[]>(settingsJson ?? "[]") ?? Array.Empty<SettingDescription>();
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			string currentCategory = null;
			foreach (SettingDescription setting in Settings) {
				string category = setting.Category is { Length: > 0 } names
					? string.Join(" › ", names.Select(n => ICSharpCode.Core.StringParser.Parse(n ?? string.Empty)))
					: null;
				if (category != currentCategory) {
					currentCategory = category;
					if (category != null)
						AddRow(new TextBlock {
							Text = category, FontWeight = FontWeights.SemiBold,
							Margin = new Thickness(0, grid.RowDefinitions.Count == 0 ? 0 : 12, 0, 2),
						});
				}
				int row = grid.RowDefinitions.Count;
				// A localized name is a ${res:...} reference (VS's "%Key%", converted by the manifest generator).
				string displayName = ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty);
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				Control editor;
				if (setting.Kind == BooleanKind) {
					editor = new CheckBox { Content = displayName, Margin = new Thickness(0, 4, 0, 4) };
					Grid.SetColumnSpan(editor, 2);
				} else {
					var label = new Label { Content = displayName + ":", Padding = new Thickness(0, 4, 8, 4) };
					Grid.SetRow(label, row);
					grid.Children.Add(label);
					if (setting.Kind == EnumKind) {
						var combo = new ComboBox { Margin = new Thickness(0, 4, 0, 4) };
						foreach (SettingChoice choice in setting.Choices ?? Array.Empty<SettingChoice>())
							combo.Items.Add(new ComboBoxItem { Content = ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id), Tag = choice.Id });
						editor = combo;
					} else if (setting.Kind == EnumArrayKind) {
						// Every entry, selected or not, in the declared order.
						var list = new ListBox { Margin = new Thickness(0, 4, 0, 4), SelectionMode = SelectionMode.Multiple };
						foreach (SettingChoice choice in setting.Choices ?? Array.Empty<SettingChoice>())
							list.Items.Add(new ListBoxItem { Content = ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id), Tag = choice.Id });
						editor = list;
					} else if (setting.Kind == StringArrayKind) {
						// One item per line.
						editor = new TextBox {
							Margin = new Thickness(0, 4, 0, 4), AcceptsReturn = true, MinLines = 3,
							VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
						};
					} else if (setting.Format == "secret") {
						// Masked on the page; the value is still stored as plain text, as every setting is.
						editor = new PasswordBox { Margin = new Thickness(0, 4, 0, 4) };
					} else if (setting.Format == "multiLine") {
						editor = new TextBox {
							Margin = new Thickness(0, 4, 0, 4), AcceptsReturn = true, MinLines = 3, TextWrapping = TextWrapping.Wrap,
							VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
						};
					} else {
						editor = new TextBox { Margin = new Thickness(0, 4, 0, 4) };
					}
					Grid.SetColumn(editor, 1);
				}
				editor.Name = ElementName(setting.Id);
				Grid.SetRow(editor, row);
				grid.Children.Add(editor);
				editors[setting.Id] = (setting, editor);
				if (setting.Description is { Length: > 0 } description) {
					string text = ICSharpCode.Core.StringParser.Parse(description);
					editor.ToolTip = text;
					var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 4) };
					AddRow(note, column: setting.Kind == BooleanKind ? 0 : 1);
				}
			}
		}

		// A row of its own: a category heading across both columns, or a description under its editor.
		void AddRow(FrameworkElement element, int column = 0)
		{
			int row = grid.RowDefinitions.Count;
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			Grid.SetRow(element, row);
			Grid.SetColumn(element, column);
			Grid.SetColumnSpan(element, 2 - column);
			grid.Children.Add(element);
			Captions.Add(element);
		}

		/// <summary>The category headings and descriptions the page shows, in order.</summary>
		public List<FrameworkElement> Captions { get; } = new List<FrameworkElement>();

		/// <summary>The x:Name of a setting's editor: its id with the dots replaced.</summary>
		public static string ElementName(string settingId) => "Setting_" + settingId.Replace('.', '_');

		public IReadOnlyList<SettingDescription> Settings { get; }

		public object Owner { get; set; }

		public object Control => grid;

		/// <summary>The editor of a setting: a CheckBox for a Boolean, a ComboBox (items tagged with their ids) for an Enum, a multi-select ListBox (likewise) for an EnumArray, otherwise a TextBox.</summary>
		public Control Editor(string settingId) => editors[settingId].Editor;

		public void LoadOptions()
		{
			foreach (var (setting, editor) in editors.Values) {
				string value = Effective(setting, read(setting.Id));
				if (editor is CheckBox box)
					box.IsChecked = value == "True";
				else if (editor is PasswordBox secret)
					secret.Password = value;
				else if (editor is ListBox list) {
					var selected = new HashSet<string>(Items(value) ?? Array.Empty<string>(), StringComparer.Ordinal);
					foreach (ListBoxItem item in list.Items)
						item.IsSelected = selected.Contains((string)item.Tag);
				} else if (editor is ComboBox combo)
					combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == value);
				else if (setting.Kind == StringArrayKind)
					((TextBox)editor).Text = string.Join(Environment.NewLine, Items(value) ?? Array.Empty<string>());
				else
					((TextBox)editor).Text = value;
			}
		}

		// The stored text when it is valid for the kind, else the default: what Settings() reads.
		static string Effective(SettingDescription setting, string stored)
		{
			switch (setting.Kind) {
				case BooleanKind:
					return bool.TryParse(stored, out bool b) ? (b ? "True" : "False") : setting.Default;
				case IntegerKind:
					return int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && InRange(setting, i) ? i.ToString(CultureInfo.InvariantCulture) : setting.Default;
				case DecimalKind:
					return decimal.TryParse(stored, DecimalStyle, CultureInfo.InvariantCulture, out decimal d) && InRange(setting, d) ? d.ToString(CultureInfo.InvariantCulture) : setting.Default;
				case EnumArrayKind:
					return stored != null && Items(stored) is { } chosen && chosen.All(id => (setting.Choices ?? Array.Empty<SettingChoice>()).Any(c => c.Id == id))
						&& chosen.Distinct(StringComparer.Ordinal).Count() == chosen.Length ? JsonSerializer.Serialize(chosen) : setting.Default;
				case StringArrayKind:
					return stored != null && Items(stored) is { } items && ItemProblem(setting, items) == null ? JsonSerializer.Serialize(items) : setting.Default;
				case EnumKind:
					return stored != null && (setting.Choices ?? Array.Empty<SettingChoice>()).Any(c => c.Id == stored) ? stored : setting.Default;
				case StringKind when Format(setting) is { } format:
					return stored != null && format.Accepts(stored) ? stored : setting.Default;
				default:
					return stored ?? setting.Default;
			}
		}

		static bool InRange(SettingDescription setting, int value) => !(value < setting.Minimum) && !(value > setting.Maximum);

		// No thousands separators: "1,75" is not 175 in either culture.
		const NumberStyles DecimalStyle = NumberStyles.Number & ~NumberStyles.AllowThousands;

		// A stored list: a JSON string array, or null when it is not one.
		static string[] Items(string json)
		{
			try {
				string[] items = JsonSerializer.Deserialize<string[]>(json);
				return items != null && items.All(i => i != null) ? items : null;
			} catch (JsonException) {
				return null;
			}
		}

		// Why a list breaks the setting's item rules, or null.
		static string ItemProblem(SettingDescription setting, string[] items)
		{
			int min = setting.MinStringLength ?? 0;
			OpenDevelop.Extensibility.Settings.SettingStringFormat format = Format(setting);
			foreach (string item in items) {
				if (format != null && !format.Accepts(item))
					return "\"" + item + "\" is not in the " + format.Name + " format";
				if (item.Length < min || item.Length > setting.MaxStringLength)
					return "\"" + item + "\" is not " + min + " to " + (setting.MaxStringLength?.ToString(CultureInfo.InvariantCulture) ?? "any") + " characters long";
			}
			if (setting.UniqueItems == true && items.Distinct(StringComparer.Ordinal).Count() != items.Length)
				return "the items are not unique";
			return null;
		}

		// The setting's format (shared with the extension's own checks), or null for free text and unknown names.
		static OpenDevelop.Extensibility.Settings.SettingStringFormat Format(SettingDescription setting)
			=> OpenDevelop.Extensibility.Settings.SettingStringFormat.FromName(setting.Format);

		static bool InRange(SettingDescription setting, decimal value) => !(value < setting.DecimalMinimum) && !(value > setting.DecimalMaximum);

		/// <summary>Writes every setting; refuses (and writes nothing) while an integer field holds no integer in its range.</summary>
		public bool SaveOptions()
		{
			var values = new List<(string Id, string Value)>();
			foreach (var (setting, editor) in editors.Values) {
				switch (editor) {
					case CheckBox box:
						values.Add((setting.Id, box.IsChecked == true ? "True" : "False"));
						break;
					case TextBox text when setting.Kind == IntegerKind:
						if (!int.TryParse(text.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) {
							warn(ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty) + ": \"" + text.Text + "\" is not a whole number.");
							return false;
						}
						if (!InRange(setting, number)) {
							warn(ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty) + ": " + number.ToString(CultureInfo.InvariantCulture)
								+ " is outside " + (setting.Minimum?.ToString(CultureInfo.InvariantCulture) ?? "...") + " to " + (setting.Maximum?.ToString(CultureInfo.InvariantCulture) ?? "...") + ".");
							return false;
						}
						values.Add((setting.Id, number.ToString(CultureInfo.InvariantCulture)));
						break;
					case TextBox text when setting.Kind == DecimalKind:
						// The invariant culture, as stored; the user's own decimal separator is accepted too.
						if (!decimal.TryParse(text.Text.Trim(), DecimalStyle, CultureInfo.InvariantCulture, out decimal amount)
							&& !decimal.TryParse(text.Text.Trim(), DecimalStyle, CultureInfo.CurrentCulture, out amount)) {
							warn(ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty) + ": \"" + text.Text + "\" is not a number.");
							return false;
						}
						if (!InRange(setting, amount)) {
							warn(ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty) + ": " + amount.ToString(CultureInfo.InvariantCulture)
								+ " is outside " + (setting.DecimalMinimum?.ToString(CultureInfo.InvariantCulture) ?? "...") + " to " + (setting.DecimalMaximum?.ToString(CultureInfo.InvariantCulture) ?? "...") + ".");
							return false;
						}
						values.Add((setting.Id, amount.ToString(CultureInfo.InvariantCulture)));
						break;
					case TextBox text when setting.Kind == StringArrayKind:
						// One item per line; blank lines are not items.
						string[] lines = text.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
						if (ItemProblem(setting, lines) is { } problem) {
							warn(ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty) + ": " + problem + ".");
							return false;
						}
						values.Add((setting.Id, JsonSerializer.Serialize(lines)));
						break;
					case ListBox list:
						// The selected entries in the declared order.
						values.Add((setting.Id, JsonSerializer.Serialize(list.Items.Cast<ListBoxItem>().Where(i => i.IsSelected).Select(i => (string)i.Tag).ToArray())));
						break;
					case ComboBox combo:
						values.Add((setting.Id, (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? setting.Default));
						break;
					case TextBox text when Format(setting) is { } format && !format.Accepts(text.Text):
						warn(ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty) + ": \"" + text.Text + "\" is not in the " + format.Name + " format.");
						return false;
					case TextBox text:
						values.Add((setting.Id, text.Text));
						break;
					case PasswordBox secret:
						values.Add((setting.Id, secret.Password));
						break;
				}
			}
			// Unchanged values are not written, so an untouched setting keeps following its default.
			foreach (var (id, value) in values) {
				if (value != Effective(editors[id].Setting, read(id)) || read(id) != null)
					write(id, value);
			}
			return true;
		}
	}
}
