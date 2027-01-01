using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
	public sealed class ExtensionSettingsPanel : IAsyncOptionPanel, IAsyncSaveOptionPanel
	{
		/// <summary>
		/// The text of a label, its string resources resolved. A resource shared with a menu or a former dialog may mark an
		/// access key, "Show &amp;tabs" or "(&amp;T)"; a settings page has none.
		/// </summary>
		public static string LabelText(string label)
		{
			string text = ICSharpCode.Core.StringParser.Parse(label);
			if (label.IndexOf("${res:", StringComparison.Ordinal) < 0 || text.IndexOf('&') < 0)
				return text;
			return System.Text.RegularExpressions.Regex.Replace(text, @"\s*\(&\w\)|&(.)", "$1");
		}

		/// <summary>The label of an editor: with one colon at its end, whether or not the text brings its own.</summary>
		public static string EditorLabel(string displayName)
			=> displayName.EndsWith(':') || displayName.EndsWith('：') ? displayName : displayName + ":";

		// A string shown over several lines where the page is narrow; the usual presenter cuts it.
		static readonly DataTemplate wrappedText = WrappedText();

		static DataTemplate WrappedText()
		{
			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
			text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
			var template = new DataTemplate { VisualTree = text };
			template.Seal();
			return template;
		}

		/// <summary>One setting, as the manifest describes it.</summary>
		public sealed record SettingDescription(string Id, string Kind, string DisplayName, string Default, int? Minimum = null, int? Maximum = null, SettingChoice[] Choices = null)
		{
			/// <summary>The feature flag whose state decides between <see cref="Default"/> and <see cref="AlternateDefault"/>; null for none.</summary>
			public string AlternateDefaultFlag { get; init; }

			/// <summary>The default an external setting declares, which <see cref="ResetToDefaults"/> puts back; null for none.</summary>
			public string DeclaredDefault { get; init; }

			/// <summary>The default, as stored text, while <see cref="AlternateDefaultFlag"/> is on.</summary>
			public string AlternateDefault { get; init; }

			/// <summary>Shown under the setting; null for none.</summary>
			public string Description { get; init; }

			/// <summary>True when a change takes effect only after a restart; the page says so under the setting.</summary>
			public bool? RequiresRestart { get; init; }

			/// <summary>The setting's help page, linked under it; null for none.</summary>
			public string HelpUri { get; init; }

			/// <summary>The display names of the setting's categories, outermost first; null when it has none. The manifest
			/// lists a category's settings together, and the page heads each run with the path.</summary>
			public string[] Category { get; init; }

			/// <summary>Further words <see cref="Filter"/> finds the setting by (VS's SearchKeywords); null for none.</summary>
			public string[] SearchKeywords { get; init; }

			/// <summary>The setting's tags (VS's Tags), which <see cref="Filter"/> also finds it by; null for none.</summary>
			public string[] Tags { get; init; }

			/// <summary>The search keywords and tags of its categories and its external provider, which <see cref="Filter"/> also finds it by.</summary>
			public string[] CategoryTerms { get; init; }

			/// <summary>A Decimal setting's range; null for none.</summary>
			public decimal? DecimalMinimum { get; init; }
			public decimal? DecimalMaximum { get; init; }

			/// <summary>A StringArray setting's item rules: lengths and whether items must be distinct.</summary>
			public int? MinStringLength { get; init; }
			public int? MaxStringLength { get; init; }
			public bool? UniqueItems { get; init; }

			/// <summary>A String or StringArray setting's SettingStringFormat name (its items' format for a list); null for free text.</summary>
			public string Format { get; init; }

			/// <summary>An ObjectArray setting's item properties (the table's columns), each described like a setting of its kind.</summary>
			public SettingDescription[] ItemProperties { get; init; }

			/// <summary>An item property's environment variable whose valid value a new row starts from instead of <see cref="Default"/>; null for none.</summary>
			public string EnvironmentVariableDefault { get; init; }

			/// <summary>True for an item property the user cannot change.</summary>
			public bool? ReadOnly { get; init; }

			/// <summary>The setting's SettingRule JSON for when it is shown, and for when it can be changed; null for always.</summary>
			public string VisibleWhen { get; init; }
			public string EnabledWhen { get; init; }

			/// <summary>Notes shown under the setting.</summary>
			public SettingMessageDescription[] Messages { get; init; }

			/// <summary>An item property's SettingUniquenessConstraint name; null for none.</summary>
			public string Uniqueness { get; init; }

			/// <summary>The item property an ObjectArray table focuses in a new row; null for the first.</summary>
			public string InitialFocusProperty { get; init; }

			/// <summary>An enum item property that also takes values outside its choices: edited as text, the choices shown as a hint.</summary>
			public bool? AllowsFreeformInput { get; init; }

			/// <summary>A sample value shown as a hint; null for none.</summary>
			public string Example { get; init; }

			/// <summary>True when an EnumArray setting reads past stored ids that are no entry; null otherwise.</summary>
			public bool? ToleratesInvalidValues { get; init; }

			/// <summary>A list setting's item count limits; null for none.</summary>
			public int? MinArrayLength { get; init; }
			public int? MaxArrayLength { get; init; }

			/// <summary>False when the user cannot add, remove or change a list setting's items; null when they can.</summary>
			public bool? AllowAdditions { get; init; }
			public bool? AllowRemovals { get; init; }
			public bool? AllowItemEditing { get; init; }

			/// <summary>True when the user may pick one item of the list as its default (VS's HasUserSelectableDefaultItem).</summary>
			public bool? HasUserSelectableDefaultItem { get; init; }

			/// <summary>True when a list setting's item order matters.</summary>
			public bool? ItemsAreOrdered { get; init; }

			/// <summary>The setting's action buttons; null for none.</summary>
			public SettingActionDescription[] Actions { get; init; }

			/// <summary>Where the actions are found: the declaring type's full name and the static property, joined by "|".</summary>
			public string ActionSource { get; init; }

			/// <summary>The actions of the setting's innermost category, shown under its heading; null for none.</summary>
			public SettingActionDescription[] CategoryActions { get; init; }

			/// <summary>Where they are found: as <see cref="ActionSource"/>, then "|" and the category's full id.</summary>
			public string CategoryActionSource { get; init; }

			/// <summary>The display-name paths of further categories whose headings link to the setting (VS's Placements); null for none.</summary>
			public string[][] Placements { get; init; }

			/// <summary>The actions of its outer categories, outermost first, each under that category's heading; null for none.</summary>
			public OuterCategoryActions[] OuterCategoryActions { get; init; }

			/// <summary>Where the category's preview is found, in the same form; null for none.</summary>
			public string CategoryPreviewSource { get; init; }

			/// <summary>An external list's item actions, acting on the selected item; null for none.</summary>
			public SettingActionDescription[] ItemActions { get; init; }
		}

		/// <summary>An outer category's actions: its path of display names, its actions and where they are found.</summary>
		public sealed record OuterCategoryActions(string[] Category, SettingActionDescription[] Actions, string Source);

		/// <summary>An action button: its title and SettingRule JSON for when it is enabled (null for always).</summary>
		public sealed record SettingActionDescription(string Title, string EnabledWhen)
		{
			/// <summary>The button's tooltip; null for none.</summary>
			public string Description { get; init; }

			/// <summary>An item action's VS DefaultActionPriority: the highest positive one runs when an item is double-clicked; null for 0.</summary>
			public int? DefaultActionPriority { get; init; }
		}

		/// <summary>
		/// Runs a setting action in its extension, in process or in its add-in host: the declaring type, the static
		/// property, the category's full id (null for the setting's own actions) and the action's index. Installed at startup.
		/// </summary>
		public static Func<Type, string, string, int, Task> InvokeActionFactory { get; set; }

		/// <summary>Runs action <c>index</c> of the setting whose <see cref="SettingDescription.ActionSource"/> is given; set by
		/// whoever creates the page, since only it knows the add-in that declares the types. Null shows the buttons disabled.</summary>
		public Func<string, int, Task> RunAction {
			get => runAction;
			set { runAction = value; ApplyRules(); }
		}
		Func<string, int, Task> runAction;

		/// <summary>Runs item action <c>index</c> of a list setting on its selected item, given as a one-item list in stored
		/// form; set by the external settings page. Null shows the item action buttons disabled.</summary>
		public Func<string, int, string, Task> RunItemAction {
			get => runItemAction;
			set { runItemAction = value; ApplyRules(); }
		}
		Func<string, int, string, Task> runItemAction;
		readonly List<Button> itemActionButtons = new List<Button>();

		/// <summary>Whether item action <c>index</c> of a list setting is available for its selected item (VS's IsEnabled), asked
		/// whenever the selection changes; buttons it answers false for are greyed. Null leaves them enabled.</summary>
		public Func<string, int, string, Task<bool>> ItemActionEnabled {
			get => itemActionEnabled;
			set { itemActionEnabled = value; foreach (string id in itemActionSettings.Keys.ToList()) _ = RefreshItemActionsAsync(id); }
		}
		Func<string, int, string, Task<bool>> itemActionEnabled;
		// Per list setting, its item action buttons with their action indexes, and the version of the last refresh.
		readonly Dictionary<string, List<(Button Button, int Index)>> itemActionSettings = new Dictionary<string, List<(Button, int)>>();
		readonly Dictionary<string, int> itemActionRefreshes = new Dictionary<string, int>();
		readonly HashSet<Button> unavailableItemActions = new HashSet<Button>();
		readonly List<Button> moveButtons = new List<Button>();

		// The headings with their buttons and previews, and the settings each of them is for.
		readonly List<(FrameworkElement Row, string[] SettingIds)> headingRows = new List<(FrameworkElement, string[])>();
		readonly List<(string Source, ContentControl Slot)> previewSlots = new List<(string Source, ContentControl Slot)>();

		/// <summary>The category preview places: the preview source and the control that shows it.</summary>
		public IReadOnlyList<(string Source, ContentControl Slot)> PreviewSlots => previewSlots;

		/// <summary>
		/// Creates the element showing a category preview from its source; set by whoever creates the page (it knows the
		/// add-in that declares the types). Setting it fills every preview slot.
		/// </summary>
		public Func<string, FrameworkElement> ShowPreview {
			get => showPreview;
			set {
				showPreview = value;
				foreach (var (source, slot) in previewSlots)
					FillPreview(source, slot);
			}
		}
		Func<string, FrameworkElement> showPreview;

		void FillPreview(string source, ContentControl slot)
		{
			try {
				slot.Content = showPreview?.Invoke(source);
			} catch (Exception ex) when (ex is FormatException || ex is InvalidOperationException) {
				slot.Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap };
			}
		}

		/// <summary>
		/// Creates a category preview's session in its extension, in process or in its add-in host: the declaring type, the
		/// static property and the category's full id. Installed at startup.
		/// </summary>
		public static Func<Type, string, string, CancellationToken, Task<ToolWindowSession>> PreviewFactory { get; set; }

		/// <summary>A <see cref="ShowPreview"/> over <see cref="PreviewFactory"/>, finding types with <paramref name="findType"/>:
		/// the preview renders like a tool window's content.</summary>
		public static Func<string, FrameworkElement> PreviewRunner(Func<string, Type> findType)
		{
			if (findType == null)
				throw new ArgumentNullException(nameof(findType));
			return source => {
				string[] parts = source?.Split('|') ?? Array.Empty<string>();
				if (parts.Length != 3 || parts.Any(p => p.Length == 0))
					throw new FormatException("Not a category preview source: " + source);
				Type type = findType(parts[0]) ?? throw new InvalidOperationException("Cannot find the type " + parts[0]);
				var create = PreviewFactory ?? throw new InvalidOperationException("No setting preview factory is installed.");
				var pad = new ExtensionToolWindowPad(type, cancellationToken => create(type, parts[1], parts[2], cancellationToken));
				var element = (FrameworkElement)pad.Control;
				element.Unloaded += (_, _) => pad.Dispose();
				return element;
			};
		}

		/// <summary>A <see cref="RunAction"/> over <see cref="InvokeActionFactory"/>, finding types with <paramref name="findType"/>.</summary>
		public static Func<string, int, Task> ActionRunner(Func<string, Type> findType)
		{
			if (findType == null)
				throw new ArgumentNullException(nameof(findType));
			return (source, index) => {
				// "type|property" or "type|property|category"; none of the three contains a bar.
				string[] parts = source?.Split('|') ?? Array.Empty<string>();
				if (parts.Length is < 2 or > 3 || parts.Any(p => p.Length == 0))
					throw new FormatException("Not a setting action source: " + source);
				Type type = findType(parts[0]) ?? throw new InvalidOperationException("Cannot find the type " + parts[0]);
				var invoke = InvokeActionFactory ?? throw new InvalidOperationException("No setting action factory is installed.");
				return invoke(type, parts[1], parts.Length == 3 ? parts[2] : null, index);
			};
		}

		/// <summary>A note under a setting: its text, severity (info, warning or error) and SettingRule JSON for when it is shown.</summary>
		public sealed record SettingMessageDescription(string Text, string Severity, string VisibleWhen);

		/// <summary>One entry of an enum setting: the stored id and the shown name.</summary>
		public sealed record SettingChoice(string Id, string DisplayName);

		public const string BooleanKind = "Boolean", IntegerKind = "Integer", DecimalKind = "Decimal", StringArrayKind = "StringArray", EnumArrayKind = "EnumArray", ObjectArrayKind = "ObjectArray", StringKind = "String", EnumKind = "Enum";

		readonly Func<string, string> read;
		readonly Action<string, string> write;
		readonly Action<string> warn;
		// An external settings provider's page: changed values are handed over together; it returns why any was refused.
		readonly Func<IReadOnlyDictionary<string, string>, Task<string[]>> writeBatch;
		// Shown and enabled as an external provider reported it.
		readonly Dictionary<string, (bool Visible, bool Enabled)> availability = new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
		// Not stretched: with layout rounding a Grid gives the height it has to spare to its rows, a pixel each, to those the filter hides too.
		readonly Grid grid = new Grid { Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Top };
		readonly Dictionary<string, (SettingDescription Setting, Control Editor)> editors = new Dictionary<string, (SettingDescription, Control)>(StringComparer.Ordinal);
		// Each setting's label, editor and description, hidden together by its VisibleWhen rule.
		readonly Dictionary<string, List<UIElement>> parts = new Dictionary<string, List<UIElement>>(StringComparer.Ordinal);
		// Each message's block, shown while its setting is shown and its own rule holds.
		readonly List<(string SettingId, TextBlock Block, OpenDevelop.Extensibility.Settings.SettingRule Visible)> messages
			= new List<(string, TextBlock, OpenDevelop.Extensibility.Settings.SettingRule)>();
		// Each action button with its EnabledWhen rule; it is shown with its setting.
		readonly List<(string SettingId, Button Button, OpenDevelop.Extensibility.Settings.SettingRule Enabled)> actionButtons
			= new List<(string, Button, OpenDevelop.Extensibility.Settings.SettingRule)>();
		readonly List<(SettingDescription Setting, OpenDevelop.Extensibility.Settings.SettingRule Visible, OpenDevelop.Extensibility.Settings.SettingRule Enabled)> rules
			= new List<(SettingDescription, OpenDevelop.Extensibility.Settings.SettingRule, OpenDevelop.Extensibility.Settings.SettingRule)>();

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
		/// <summary>
		/// An external settings provider's page: <paramref name="read"/> gives the values the provider reported, and the
		/// values the user changed are handed to <paramref name="writeBatch"/> together on save, which returns why any of
		/// them was refused (none when all were stored).
		/// </summary>
		public ExtensionSettingsPanel(string settingsJson, Func<string, string> read, Func<IReadOnlyDictionary<string, string>, Task<string[]>> writeBatch, Action<string> warn)
			: this(settingsJson, read, (_, _) => throw new InvalidOperationException("An external settings page writes in batches."), warn)
		{
			this.writeBatch = writeBatch ?? throw new ArgumentNullException(nameof(writeBatch));
		}

		/// <summary>
		/// Shows or hides, and enables or disables, a setting as its external provider reports; <paramref name="note"/> (a
		/// read error or why it is disabled) is shown in its tooltip. Rules still apply on top.
		/// </summary>
		public void SetAvailability(string settingId, bool visible, bool enabled, string note)
		{
			if (!editors.TryGetValue(settingId, out var entry))
				return;
			availability[settingId] = (visible, enabled);
			if (!rules.Any(r => r.Setting == entry.Setting))
				rules.Add((entry.Setting, null, null));
			// A later report replaces the earlier note instead of adding to it.
			if (!baseToolTips.TryGetValue(settingId, out object baseTip))
				baseToolTips[settingId] = baseTip = entry.Editor.ToolTip;
			entry.Editor.ToolTip = string.IsNullOrEmpty(note) ? baseTip
				: (baseTip is string tip ? tip + Environment.NewLine : string.Empty) + note;
			ApplyRules();
		}

		readonly Dictionary<string, object> baseToolTips = new Dictionary<string, object>(StringComparer.Ordinal);
		bool loading;

		/// <summary>True once the user has edited a value since the page last loaded its values.</summary>
		public bool HasUserChanges { get; private set; }

		void MarkUserChange()
		{
			if (!loading)
				HasUserChanges = true;
		}

		public ExtensionSettingsPanel(string settingsJson, Func<string, string> read, Action<string, string> write, Action<string> warn)
		{
			this.read = read ?? throw new ArgumentNullException(nameof(read));
			this.write = write ?? throw new ArgumentNullException(nameof(write));
			this.warn = warn ?? throw new ArgumentNullException(nameof(warn));
			settings = (JsonSerializer.Deserialize<SettingDescription[]>(settingsJson ?? "[]") ?? Array.Empty<SettingDescription>())
				.Select(s => s.AlternateDefaultFlag != null && bool.TryParse(read(s.AlternateDefaultFlag), out bool on) && on ? s with { Default = s.AlternateDefault } : s)
				.ToArray();
			filterBox.TextChanged += (_, _) => ApplyRules();
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			string currentCategory = null;
			// Headings whose category actions are shown, so each category's buttons appear once.
			var shownCategoryActions = new HashSet<string>(StringComparer.Ordinal);
			string Heading(string[] path) => string.Join(" › ", (path ?? Array.Empty<string>()).Select(n => LabelText(n ?? string.Empty)));
			// Settings placed under further categories (VS's Placements), linked from those categories' headings once.
			var placed = Settings.SelectMany(s => (s.Placements ?? Array.Empty<string[]>()).Select(p => (Heading: Heading(p), Setting: s)))
				.GroupBy(p => p.Heading, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(p => p.Setting).Distinct().ToList(), StringComparer.Ordinal);
			var linkedHeadings = new HashSet<string>(StringComparer.Ordinal);
			// The rows of a heading go when the filter hides all the settings below it or linked from it.
			void AddHeadingRow(string heading, FrameworkElement element)
			{
				AddRow(element);
				headingRows.Add((element, Settings.Where(s => Heading(s.Category) is string own
						&& (own == heading || own.StartsWith(heading + " › ", StringComparison.Ordinal)))
					.Concat(placed.TryGetValue(heading, out var linked) ? linked : Enumerable.Empty<SettingDescription>())
					.Select(s => s.Id).Distinct().ToArray()));
			}
			void AddPlacementLinks(string heading)
			{
				if (!placed.TryGetValue(heading, out var targets) || !linkedHeadings.Add(heading))
					return;
				foreach (SettingDescription target in targets) {
					var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(ICSharpCode.Core.StringParser.Parse(target.DisplayName ?? target.Id)));
					string targetId = target.Id;
					link.Click += (_, _) => FocusSetting(targetId);
					var block = new TextBlock(link) { Margin = new Thickness(0, 2, 0, 2) };
					AddRow(block, column: 1);
					Part(targetId, block);
					placementLinks.Add((targetId, block));
				}
			}
			foreach (SettingDescription setting in Settings) {
				string category = setting.Category is { Length: > 0 } names
					? string.Join(" › ", names.Select(n => LabelText(n ?? string.Empty)))
					: null;
				// An outer category's actions go under its own heading, before the first of its settings.
				foreach (OuterCategoryActions outer in setting.OuterCategoryActions ?? Array.Empty<OuterCategoryActions>()) {
					string heading = string.Join(" › ", (outer.Category ?? Array.Empty<string>()).Select(n => LabelText(n ?? string.Empty)));
					if (outer.Actions is not { Length: > 0 } || outer.Source == null || !shownCategoryActions.Add(heading))
						continue;
					AddHeadingRow(heading, new TextBlock {
						Text = heading, FontWeight = FontWeights.SemiBold,
						Margin = new Thickness(0, grid.RowDefinitions.Count == 0 ? 0 : 12, 0, 2),
					});
					AddHeadingRow(heading, ActionButtonRow(CategoryKey(heading), outer.Actions, outer.Source));
					AddPlacementLinks(heading);
					currentCategory = null;
				}
				if (category != currentCategory) {
					currentCategory = category;
					if (category != null) {
						AddHeadingRow(category, new TextBlock {
							Text = category, FontWeight = FontWeights.SemiBold,
							Margin = new Thickness(0, grid.RowDefinitions.Count == 0 ? 0 : 12, 0, 2),
						});
						if (setting.CategoryActions is { Length: > 0 } && setting.CategoryActionSource != null && shownCategoryActions.Add(category)) {
							var buttons = ActionButtonRow(CategoryKey(category), setting.CategoryActions, setting.CategoryActionSource);
							AddHeadingRow(category, buttons);
						}
						AddPlacementLinks(category);
						if (setting.CategoryPreviewSource != null) {
							var slot = new ContentControl { Margin = new Thickness(0, 4, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch };
							previewSlots.Add((setting.CategoryPreviewSource, slot));
							// Leaving the page disposes the preview's session; coming back creates a new one.
							string previewSource = setting.CategoryPreviewSource;
							slot.Unloaded += (_, _) => slot.Content = null;
							slot.Loaded += (_, _) => { if (slot.Content == null) FillPreview(previewSource, slot); };
							AddHeadingRow(category, slot);
						}
					}
				}
				int row = grid.RowDefinitions.Count;
				// A localized name is a ${res:...} reference (VS's "%Key%", converted by the manifest generator).
				string displayName = LabelText(setting.DisplayName ?? string.Empty);
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				Control editor;
				if (setting.Kind == BooleanKind) {
					editor = new CheckBox { Content = displayName, ContentTemplate = wrappedText, Margin = new Thickness(0, 4, 0, 4) };
					Grid.SetColumnSpan(editor, 2);
				} else {
					var label = new Label { Content = EditorLabel(displayName), ContentTemplate = wrappedText, MaxWidth = 280, Padding = new Thickness(0, 4, 8, 4) };
					Grid.SetRow(label, row);
					grid.Children.Add(label);
					Part(setting.Id, label);
					if (setting.Kind == EnumKind) {
						var combo = new ComboBox { Margin = new Thickness(0, 4, 0, 4) };
						foreach (SettingChoice choice in setting.Choices ?? Array.Empty<SettingChoice>())
							combo.Items.Add(new ComboBoxItem { Content = ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id), ContentTemplate = wrappedText, Tag = choice.Id });
						editor = combo;
					} else if (setting.Kind == ObjectArrayKind) {
						editor = ObjectArrayGrid(setting);
					} else if (setting.Kind == EnumArrayKind) {
						// Every entry, selected or not, in the declared order.
						var list = new ListBox { Margin = new Thickness(0, 4, 0, 4), SelectionMode = SelectionMode.Multiple };
						string listId = setting.Id;
						foreach (SettingChoice choice in setting.Choices ?? Array.Empty<SettingChoice>()) {
							var entry = new ListBoxItem { Content = ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id), Tag = choice.Id };
							// The entry last clicked or focused is the one item actions act on (selection here means "in the list").
							entry.GotKeyboardFocus += (_, _) => SetCurrentEntry(listId, entry);
							entry.PreviewMouseLeftButtonDown += (_, _) => SetCurrentEntry(listId, entry);
							list.Items.Add(entry);
						}
						editor = list;
					} else if (setting.Kind == StringArrayKind) {
						// One item per line. Saving refuses items added or removed against the setting's flags; an edited line is a
						// removal and an addition, so with AllowItemEditing off it needs both (VS's edit is the same pair of steps).
						editor = new TextBox {
							Margin = new Thickness(0, 4, 0, 4), AcceptsReturn = true, MinLines = 3,
							VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
							IsReadOnly = setting.AllowAdditions == false && setting.AllowRemovals == false,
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
				Part(setting.Id, editor);
				WatchForRules(editor);
				if (setting.EnabledWhen != null)
					rules.Add((setting, Rule(setting.VisibleWhen), Rule(setting.EnabledWhen)));
				if (setting.Description is { Length: > 0 } description) {
					string text = ICSharpCode.Core.StringParser.Parse(description);
					editor.ToolTip = text;
					var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 4) };
					AddRow(note, column: setting.Kind == BooleanKind ? 0 : 1);
					Part(setting.Id, note);
				}
				if (setting.Kind == ObjectArrayKind && setting.ItemsAreOrdered == true && setting.AllowItemEditing != false) {
					// An ordered table's rows can be moved (VS's ItemsAreOrdered); a string list is reordered by editing its lines.
					var order = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
					string settingId = setting.Id;
					foreach (var (text, delta) in new[] { (T("MoveUp", "Move up"), -1), (T("MoveDown", "Move down"), 1) }) {
						var move = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
						move.Click += (_, _) => MoveSelectedRow(settingId, delta);
						order.Children.Add(move);
						moveButtons.Add(move);
					}
					AddRow(order, column: 1);
					Part(setting.Id, order);
				}
				if (setting.RequiresRestart == true) {
					var restart = new TextBlock { Text = RestartNote, TextWrapping = TextWrapping.Wrap, FontStyle = FontStyles.Italic, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 4) };
					AddRow(restart, column: setting.Kind == BooleanKind ? 0 : 1);
					Part(setting.Id, restart);
					restartNotes[setting.Id] = restart;
				}
				if (setting.HelpUri is { Length: > 0 } help && Uri.TryCreate(help, UriKind.Absolute, out Uri helpUri)
					&& (helpUri.Scheme == Uri.UriSchemeHttps || helpUri.Scheme == Uri.UriSchemeHttp)) {
					var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(T("LearnMore", "Learn more"))) { NavigateUri = helpUri, ToolTip = helpUri.ToString() };
					link.RequestNavigate += (_, e) => {
						try {
							ShellOpener.Current.OpenLink(e.Uri.ToString());
						} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
							warn?.Invoke(ex.Message);
						}
						e.Handled = true;
					};
					var helpBlock = new TextBlock(link) { Margin = new Thickness(0, 0, 0, 4) };
					AddRow(helpBlock, column: setting.Kind == BooleanKind ? 0 : 1);
					Part(setting.Id, helpBlock);
					helpLinks[setting.Id] = link;
				}
				if (setting.Example is { Length: > 0 } example)
					editor.ToolTip = (editor.ToolTip is string tip ? tip + Environment.NewLine : string.Empty) + "Example: " + example;
				foreach (SettingMessageDescription message in setting.Messages ?? Array.Empty<SettingMessageDescription>()) {
					if (message?.Text == null)
						continue;
					var block = new TextBlock {
						Text = ICSharpCode.Core.StringParser.Parse(message.Text), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4),
						Foreground = message.Severity switch {
							"error" => System.Windows.Media.Brushes.Firebrick,
							"warning" => System.Windows.Media.Brushes.DarkOrange,
							_ => ThemeBrush.Get(System.Windows.SystemColors.GrayTextBrushKey),
						},
						Tag = message.Severity ?? "info",
					};
					AddRow(block, column: setting.Kind == BooleanKind ? 0 : 1);
					messages.Add((setting.Id, block, Rule(message.VisibleWhen)));
				}
				if (setting.Actions is { Length: > 0 } actions && setting.ActionSource != null) {
					var buttons = ActionButtonRow(setting.Id, actions, setting.ActionSource);
					AddRow(buttons, column: setting.Kind == BooleanKind ? 0 : 1);
					Part(setting.Id, buttons);
				}
				if (setting.ItemActions is { Length: > 0 } itemActions && (setting.Kind == StringArrayKind || setting.Kind == ObjectArrayKind || setting.Kind == EnumArrayKind)) {
					var itemButtons = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
					for (int index = 0; index < itemActions.Length; index++) {
						if (itemActions[index]?.Title == null)
							continue;
						var button = new Button {
							Content = ICSharpCode.Core.StringParser.Parse(itemActions[index].Title), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0),
							ToolTip = itemActions[index].Description is { } tip ? ICSharpCode.Core.StringParser.Parse(tip) : null,
						};
						int actionIndex = index;
						string settingId = setting.Id;
						button.Click += async (_, _) => await RunItemActionAsync(button, settingId, actionIndex);
						itemButtons.Children.Add(button);
						itemActionButtons.Add(button);
						if (!itemActionSettings.TryGetValue(settingId, out var listed))
							itemActionSettings[settingId] = listed = new List<(Button, int)>();
						listed.Add((button, actionIndex));
					}
					string refreshId = setting.Id;
					switch (editors[setting.Id].Editor) {
						case DataGrid grid:
							grid.SelectionChanged += (_, _) => _ = RefreshItemActionsAsync(refreshId);
							break;
						case TextBox text:
							text.SelectionChanged += (_, _) => _ = RefreshItemActionsAsync(refreshId);
							break;
					}
					AddRow(itemButtons, column: 1);
					Part(setting.Id, itemButtons);
					if (DefaultItemAction(itemActions) is int defaultAction && editors[setting.Id].Editor is DataGrid table) {
						// Double-clicking a row runs the item's default action (VS's DefaultActionPriority).
						string defaultSettingId = setting.Id;
						Button defaultButton = itemButtons.Children.OfType<Button>().ElementAt(itemActions.Take(defaultAction).Count(a => a?.Title != null));
						table.MouseDoubleClick += async (_, e) => {
							if (table.SelectedItem is System.Data.DataRowView && defaultButton.IsEnabled) {
								e.Handled = true;
								await RunItemActionAsync(defaultButton, defaultSettingId, defaultAction);
							}
						};
					}
					if (!rules.Any(r => r.Setting == setting))
						rules.Add((setting, Rule(setting.VisibleWhen), Rule(setting.EnabledWhen)));
				}
				if (setting.HasUserSelectableDefaultItem == true && writeBatch == null
					&& (setting.Kind == StringArrayKind || setting.Kind == ObjectArrayKind || setting.Kind == EnumArrayKind)) {
					// VS's HasUserSelectableDefaultItem: one item of the list, picked here, is its default.
					string listId = setting.Id;
					var defaultRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
					var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
					var pick = new Button { Content = T("SetAsDefault", "Set as default"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
					var clear = new Button { Content = T("ClearDefault", "Clear default"), Padding = new Thickness(8, 2, 8, 2) };
					pick.Click += (_, _) => {
						if (SelectedItem(listId) is { } item)
							SetDefaultItem(listId, item);
						else
							warn(T("SelectItemFirst", "Select an item first."));
					};
					clear.Click += (_, _) => SetDefaultItem(listId, null);
					defaultRow.Children.Add(label);
					defaultRow.Children.Add(pick);
					defaultRow.Children.Add(clear);
					defaultItemLabels[listId] = label;
					AddRow(defaultRow, column: 1);
					Part(setting.Id, defaultRow);
				}
				if (setting.VisibleWhen != null && !rules.Any(r => r.Setting == setting))
					rules.Add((setting, Rule(setting.VisibleWhen), Rule(setting.EnabledWhen)));
			}
			ApplyRules();
			if (settings.Any(s => s.DeclaredDefault != null)) {
				AddPageButton(ICSharpCode.Core.StringParser.Parse("${res:Dialog.Options.ResetToDefaults}"), () => {
					ResetToDefaults();
					return Task.CompletedTask;
				});
			}
		}

		// The category headings' buttons are keyed apart from any setting id.
		static string CategoryKey(string heading) => "\u0001" + heading;

		WrapPanel ActionButtonRow(string key, SettingActionDescription[] actions, string source)
		{
			var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
			for (int index = 0; index < actions.Length; index++) {
				if (actions[index]?.Title == null)
					continue;
				var button = new Button {
					Content = ICSharpCode.Core.StringParser.Parse(actions[index].Title), Padding = new Thickness(8, 2, 8, 2),
					Margin = new Thickness(0, 0, 6, 0),
				};
				int actionIndex = index;
				button.Click += async (_, _) => await RunActionAsync(button, source, actionIndex);
				buttons.Children.Add(button);
				actionButtons.Add((key, button, Rule(actions[index].EnabledWhen)));
			}
			return buttons;
		}

		/// <summary>The selected item of a StringArray (the line at the caret) or ObjectArray (the selected row) or EnumArray (the entry last clicked or focused) setting as a
		/// one-item list in stored form; null when nothing is selected or the row is not valid.</summary>
		public string SelectedItem(string settingId)
		{
			var (setting, editor) = editors[settingId];
			switch (editor) {
				case TextBox text when setting.Kind == StringArrayKind:
					int caret = Math.Min(text.CaretIndex, text.Text.Length);
					int start = caret == 0 ? 0 : text.Text.LastIndexOf('\n', caret - 1) + 1;
					int end = text.Text.IndexOf('\n', start);
					string line = (end < 0 ? text.Text.Substring(start) : text.Text.Substring(start, end - start)).TrimEnd('\r');
					return line.Length == 0 ? null : JsonSerializer.Serialize(new[] { line });
				case ListBox when setting.Kind == EnumArrayKind:
					return currentEntries.TryGetValue(settingId, out ListBoxItem entry) && entry.Tag is string id ? JsonSerializer.Serialize(new[] { id }) : null;
				case DataGrid table when table.SelectedItem is System.Data.DataRowView view:
					var row = new object[setting.ItemProperties.Length];
					for (int c = 0; c < row.Length; c++) {
						SettingDescription property = setting.ItemProperties[c];
						object cell = view[property.Id];
						if (Cell(property, cell is DBNull ? (property.Kind == BooleanKind ? (object)(property.Default == "True") : property.Default) : cell) is not { } typed)
							return null;
						row[c] = typed;
					}
					return WriteObjects(setting, new List<object[]> { row });
				default:
					return null;
			}
		}

		/// <summary>The index of the item action that runs on a double-click: the highest positive DefaultActionPriority, the first on a tie; null for none.</summary>
		public static int? DefaultItemAction(IReadOnlyList<SettingActionDescription> actions)
		{
			int? best = null;
			for (int index = 0; index < actions.Count; index++) {
				if (actions[index]?.Title != null && actions[index].DefaultActionPriority is int priority && priority > 0
					&& (best == null || priority > actions[best.Value].DefaultActionPriority))
					best = index;
			}
			return best;
		}

		async Task RunItemActionAsync(Button button, string settingId, int index)
		{
			var run = runItemAction;
			if (run == null)
				return;
			string item = SelectedItem(settingId);
			if (item == null) {
				warn(T("SelectItemFirst", "Select an item first."));
				return;
			}
			button.IsEnabled = false;
			try {
				await run(settingId, index, item);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				warn(ex.Message);
			} finally {
				ApplyRules();
			}
		}

		// Asks which item actions the selected item allows and greys the others; a newer selection's answer wins.
		async Task RefreshItemActionsAsync(string settingId)
		{
			if (!itemActionSettings.TryGetValue(settingId, out var buttons))
				return;
			int version = itemActionRefreshes[settingId] = (itemActionRefreshes.TryGetValue(settingId, out int last) ? last : 0) + 1;
			var ask = itemActionEnabled;
			string item = ask == null ? null : SelectedItem(settingId);
			var unavailable = new List<Button>();
			if (item != null) {
				foreach (var (button, index) in buttons) {
					bool available;
					try {
						available = await ask(settingId, index, item);
					} catch (Exception ex) when (ex is not OperationCanceledException) {
						available = true; // the click reports why
					}
					if (itemActionRefreshes[settingId] != version)
						return;
					if (!available)
						unavailable.Add(button);
				}
			}
			foreach (var (button, _) in buttons)
				unavailableItemActions.Remove(button);
			unavailableItemActions.UnionWith(unavailable);
			ApplyRules();
		}

		/// <summary>The item action buttons under a list setting, in order.</summary>
		public IReadOnlyList<Button> ItemActionButtons(string settingId)
			=> parts.TryGetValue(settingId, out var list) ? list.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Button>()).Where(itemActionButtons.Contains).ToList() : Array.Empty<Button>();

		// One click at a time per button; a failure is reported, not thrown into the dispatcher.
		async Task RunActionAsync(Button button, string source, int index)
		{
			var run = runAction;
			if (run == null)
				return;
			button.IsEnabled = false;
			try {
				await run(source, index);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				warn(ex.Message);
			} finally {
				ApplyRules();
			}
		}

		void Part(string settingId, UIElement element)
		{
			if (!parts.TryGetValue(settingId, out List<UIElement> list))
				parts[settingId] = list = new List<UIElement>();
			list.Add(element);
		}

		static OpenDevelop.Extensibility.Settings.SettingRule Rule(string json)
		{
			if (string.IsNullOrEmpty(json))
				return null;
			try {
				return OpenDevelop.Extensibility.Settings.SettingRule.FromJson(json);
			} catch (Exception ex) when (ex is FormatException || ex is JsonException) {
				return null; // a rule the page cannot read does not hide anything
			}
		}

		// Rules follow the values as the user edits them.
		void WatchForRules(Control editor)
		{
			switch (editor) {
				case CheckBox box:
					box.Checked += (_, _) => { MarkUserChange(); ApplyRules(); };
					box.Unchecked += (_, _) => { MarkUserChange(); ApplyRules(); };
					break;
				case ComboBox combo:
					combo.SelectionChanged += (_, _) => { MarkUserChange(); ApplyRules(); };
					break;
				case TextBox text:
					text.TextChanged += (_, _) => { MarkUserChange(); ApplyRules(); };
					break;
				case PasswordBox secret:
					secret.PasswordChanged += (_, _) => { MarkUserChange(); ApplyRules(); };
					break;
				case ListBox list:
					list.SelectionChanged += (_, _) => MarkUserChange();
					break;
				case DataGrid table:
					table.CellEditEnding += (_, _) => MarkUserChange();
					table.AddingNewItem += (_, _) => MarkUserChange();
					table.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Delete) MarkUserChange(); };
					break;
			}
		}

		// The items of each string list as loaded, so saving can tell additions and removals apart.
		readonly Dictionary<string, string[]> loadedItems = new Dictionary<string, string[]>(StringComparer.Ordinal);

		/// <summary>Why a string list may not change from <paramref name="loaded"/> to <paramref name="items"/> under its
		/// AllowAdditions and AllowRemovals flags (counting repeated items), or null.</summary>
		public static string ChangeProblem(SettingDescription setting, IReadOnlyList<string> loaded, IReadOnlyList<string> items)
		{
			var remaining = loaded.GroupBy(i => i, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
			bool added = false;
			foreach (string item in items) {
				if (remaining.TryGetValue(item, out int count) && count > 0)
					remaining[item] = count - 1;
				else
					added = true;
			}
			bool removed = remaining.Values.Any(c => c > 0);
			if (added && setting.AllowAdditions == false)
				return removed && setting.AllowItemEditing == false ? T("ItemsNotEditable", "items cannot be edited") : T("ItemsNotAddable", "items cannot be added");
			if (removed && setting.AllowRemovals == false)
				return added && setting.AllowItemEditing == false ? T("ItemsNotEditable", "items cannot be edited") : T("ItemsNotRemovable", "items cannot be removed");
			return null;
		}

		// Per enum list, the entry item actions act on.
		readonly Dictionary<string, ListBoxItem> currentEntries = new Dictionary<string, ListBoxItem>(StringComparer.Ordinal);

		/// <summary>Makes <paramref name="entry"/> the entry an enum list's item actions act on (as clicking or focusing it does).</summary>
		/// <summary>
		/// Replaces an enum or enum-array setting's entries with those its provider's GetEnumValues callback gave, keeping
		/// the entries the editor shows chosen when they are still offered. Call before <see cref="LoadOptions"/>.
		/// </summary>
		public void SetChoices(string settingId, IReadOnlyList<SettingChoice> choices)
		{
			if (!editors.TryGetValue(settingId, out var current))
				return;
			SettingChoice[] next = (choices ?? Array.Empty<SettingChoice>()).ToArray();
			if ((current.Setting.Choices ?? Array.Empty<SettingChoice>()).SequenceEqual(next))
				return;
			SettingDescription changed = current.Setting with { Choices = next };
			if (changed.Kind == EnumKind && (changed.Default == null || !next.Any(c => c.Id == changed.Default)))
				changed = changed with { Default = next.Length > 0 ? next[0].Id : string.Empty };
			editors[settingId] = (changed, current.Editor);
			for (int i = 0; i < settings.Length; i++) {
				if (settings[i].Id == settingId)
					settings[i] = changed;
			}
			for (int i = 0; i < rules.Count; i++) {
				if (rules[i].Setting.Id == settingId)
					rules[i] = (changed, rules[i].Visible, rules[i].Enabled);
			}
			bool wasLoading = loading;
			loading = true;
			try {
				if (current.Editor is ComboBox combo) {
					string chosen = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
					combo.Items.Clear();
					foreach (SettingChoice choice in next)
						combo.Items.Add(new ComboBoxItem { Content = ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id), ContentTemplate = wrappedText, Tag = choice.Id });
					combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == chosen);
				} else if (current.Editor is ListBox list) {
					var chosen = new HashSet<string>(list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag as string), StringComparer.Ordinal);
					list.Items.Clear();
					foreach (SettingChoice choice in next) {
						var entry = new ListBoxItem { Content = ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id), Tag = choice.Id };
						entry.GotKeyboardFocus += (_, _) => SetCurrentEntry(settingId, entry);
						entry.PreviewMouseLeftButtonDown += (_, _) => SetCurrentEntry(settingId, entry);
						list.Items.Add(entry);
						if (chosen.Contains(choice.Id))
							entry.IsSelected = true;
					}
				}
			} finally {
				loading = wasLoading;
			}
		}

		public void SetCurrentEntry(string settingId, ListBoxItem entry)
		{
			if (currentEntries.TryGetValue(settingId, out ListBoxItem current) && current == entry)
				return;
			currentEntries[settingId] = entry;
			_ = RefreshItemActionsAsync(settingId);
		}

		// Per list offering a user-selected default: the picked item (a one-item list in stored form, or null) and its label.
		readonly Dictionary<string, string> defaultItems = new Dictionary<string, string>(StringComparer.Ordinal);
		readonly Dictionary<string, TextBlock> defaultItemLabels = new Dictionary<string, TextBlock>(StringComparer.Ordinal);

		/// <summary>The item picked as a list's default, as a one-item list in stored form; null for none.</summary>
		public string DefaultItem(string settingId) => defaultItems.TryGetValue(settingId, out string item) ? item : null;

		/// <summary>Picks <paramref name="item"/> (a one-item list in stored form; null for none) as a list's default, saved with the page.</summary>
		public void SetDefaultItem(string settingId, string item)
		{
			if (!defaultItemLabels.TryGetValue(settingId, out TextBlock label))
				return;
			defaultItems[settingId] = string.IsNullOrEmpty(item) ? null : item;
			label.Text = DescribeItem(editors[settingId].Setting, defaultItems[settingId]) is { } shown ? T("DefaultItem", "Default: {0}", shown) : T("NoDefaultItem", "Default: none");
			if (!loading)
				HasUserChanges = true;
		}

		// A one-item list as shown: a string item as is, an enum entry by its name, an object by its JSON.
		static string DescribeItem(SettingDescription setting, string item)
		{
			if (item == null)
				return null;
			try {
				using var document = JsonDocument.Parse(item);
				if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() != 1)
					return item;
				JsonElement element = document.RootElement[0];
				if (element.ValueKind != JsonValueKind.String)
					return element.GetRawText();
				string text = element.GetString();
				return setting.Choices?.FirstOrDefault(c => c.Id == text) is { } choice ? ICSharpCode.Core.StringParser.Parse(choice.DisplayName ?? choice.Id) : text;
			} catch (JsonException) {
				return item;
			}
		}

		/// <summary>Brings a setting's editor into view and focuses it, as a placement link does.</summary>
		public void FocusSetting(string settingId)
		{
			if (!editors.TryGetValue(settingId, out var entry))
				return;
			entry.Editor.BringIntoView();
			entry.Editor.Focus();
		}

		/// <summary>The placement links to a setting shown under other categories' headings.</summary>
		public IReadOnlyList<TextBlock> PlacementLinks(string settingId)
			=> placementLinks.Where(l => l.SettingId == settingId).Select(l => l.Block).ToList();
		readonly List<(string SettingId, TextBlock Block)> placementLinks = new List<(string, TextBlock)>();

		/// <summary>Shows and enables each setting as its rules say, for the values now on the page.</summary>
		public void ApplyRules()
		{
			// Settings without rules: shown unless the filter leaves them out.
			foreach (SettingDescription setting in Settings) {
				if (!parts.TryGetValue(setting.Id, out List<UIElement> settingParts) || rules.Any(r => r.Setting == setting))
					continue;
				foreach (UIElement element in settingParts)
					element.Visibility = MatchesFilter(setting) ? Visibility.Visible : Visibility.Collapsed;
			}
			foreach (var (setting, visible, enabled) in rules) {
				bool show = MatchesFilter(setting) && (visible?.Evaluate(CurrentValue, Environment.GetEnvironmentVariable) ?? true);
				bool enable = enabled?.Evaluate(CurrentValue, Environment.GetEnvironmentVariable) ?? true;
				if (availability.TryGetValue(setting.Id, out var reported)) {
					show &= reported.Visible;
					enable &= reported.Enabled;
				}
				foreach (UIElement element in parts[setting.Id])
					element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
				editors[setting.Id].Editor.IsEnabled = enable;
			}
			foreach (var (row, settingIds) in headingRows)
				row.Visibility = string.IsNullOrWhiteSpace(filterBox.Text) || settingIds.Any(id => editors[id].Editor.Visibility == Visibility.Visible)
					? Visibility.Visible : Visibility.Collapsed;
			foreach (Button button in itemActionButtons)
				button.IsEnabled = runItemAction != null && !unavailableItemActions.Contains(button);
			foreach (var (settingId, button, enabled) in actionButtons)
				button.IsEnabled = runAction != null && (enabled?.Evaluate(CurrentValue, Environment.GetEnvironmentVariable) ?? true);
			foreach (var (settingId, block, visible) in messages) {
				bool settingShown = parts[settingId].All(p => p.Visibility == Visibility.Visible);
				block.Visibility = settingShown && (visible?.Evaluate(CurrentValue, Environment.GetEnvironmentVariable) ?? true) ? Visibility.Visible : Visibility.Collapsed;
			}
		}

		/// <summary>
		/// The text of the page's filter box: only settings whose display name, id, description, search keywords or tags,
		/// or a table column's name or tags, contain it (ignoring case) are shown. Empty shows every setting.
		/// </summary>
		public string Filter {
			get => filterBox.Text;
			set => filterBox.Text = value ?? string.Empty;
		}

		readonly TextBox filterBox = new TextBox { Margin = new Thickness(0, 0, 0, 4), ToolTip = T("Filter", "Filter the settings by name, description, keywords or tags") };

		/// <summary>True when <paramref name="setting"/> matches <paramref name="filter"/> as <see cref="Filter"/> describes.</summary>
		public static bool Matches(SettingDescription setting, string filter)
		{
			if (string.IsNullOrWhiteSpace(filter))
				return true;
			string query = filter.Trim();
			bool Has(string text) => !string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.OrdinalIgnoreCase);
			return Has(LabelText(setting.DisplayName ?? string.Empty)) || Has(setting.Id)
				|| Has(setting.Description == null ? null : ICSharpCode.Core.StringParser.Parse(setting.Description))
				|| (setting.SearchKeywords ?? Array.Empty<string>()).Any(k => Has(ICSharpCode.Core.StringParser.Parse(k ?? string.Empty)))
				|| (setting.Tags ?? Array.Empty<string>()).Any(Has)
				|| (setting.Category ?? Array.Empty<string>()).Any(c => Has(ICSharpCode.Core.StringParser.Parse(c ?? string.Empty)))
				|| (setting.CategoryTerms ?? Array.Empty<string>()).Any(t => Has(ICSharpCode.Core.StringParser.Parse(t ?? string.Empty)))
				|| (setting.ItemProperties ?? Array.Empty<SettingDescription>()).Any(p => p != null
					&& (Has(ICSharpCode.Core.StringParser.Parse(p.DisplayName ?? string.Empty)) || (p.Tags ?? Array.Empty<string>()).Any(Has)));
		}

		bool MatchesFilter(SettingDescription setting) => Matches(setting, filterBox.Text);

		// A setting's value as stored text: what its editor holds now, or for a setting not on this page its stored value.
		string CurrentValue(string settingId)
		{
			if (!editors.TryGetValue(settingId, out var entry))
				return read(settingId);
			switch (entry.Editor) {
				case CheckBox box:
					return box.IsChecked == true ? "True" : "False";
				case ComboBox combo:
					return (combo.SelectedItem as ComboBoxItem)?.Tag as string;
				case PasswordBox secret:
					return secret.Password;
				case TextBox text:
					return entry.Setting.Kind == IntegerKind || entry.Setting.Kind == DecimalKind ? text.Text.Trim() : text.Text;
				default:
					return Effective(entry.Setting, read(settingId));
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

		public IReadOnlyList<SettingDescription> Settings => settings;

		SettingDescription[] settings;

		public object Owner { get; set; }

		public object Control {
			get {
				if (root == null) {
					DockPanel.SetDock(notes, Dock.Top);
					var filterRow = new DockPanel { Margin = new Thickness(8, 8, 8, 0) };
					var filterLabel = new Label { Content = ICSharpCode.Core.StringParser.Parse("${res:ResourceEditor.Filter}"), Padding = new Thickness(0, 2, 8, 2), Target = filterBox };
					DockPanel.SetDock(filterLabel, Dock.Left);
					filterRow.Children.Add(filterLabel);
					filterRow.Children.Add(filterBox);
					DockPanel.SetDock(filterRow, Dock.Top);
					root = new DockPanel { Children = { filterRow, notes, grid } };
				}
				return root;
			}
		}
		DockPanel root;
		// Page-level notes above the settings, such as an external provider's dynamic messages.
		readonly StackPanel notes = new StackPanel { Margin = new Thickness(8, 8, 8, 0) };

		/// <summary>Shows <paramref name="texts"/> above the settings, replacing any shown before.</summary>
		public void ShowNotes(IEnumerable<string> texts)
		{
			notes.Children.Clear();
			if (pageButtons.Children.Count > 0)
				notes.Children.Add(pageButtons);
			foreach (string text in texts ?? Enumerable.Empty<string>())
				notes.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
		}

		/// <summary>Adds a button above the settings that runs <paramref name="click"/>, disabled while it runs.</summary>
		public Button AddPageButton(string text, Func<Task> click)
		{
			if (click == null)
				throw new ArgumentNullException(nameof(click));
			var button = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 4), HorizontalAlignment = HorizontalAlignment.Left };
			button.Click += async (_, _) => {
				button.IsEnabled = false;
				try {
					await click();
				} finally {
					button.IsEnabled = true;
				}
			};
			pageButtons.Children.Add(button);
			if (pageButtons.Parent == null)
				notes.Children.Insert(0, pageButtons);
			return button;
		}
		readonly WrapPanel pageButtons = new WrapPanel();

		/// <summary>The buttons above the settings.</summary>
		public IReadOnlyList<Button> PageButtons => pageButtons.Children.OfType<Button>().ToList();

		/// <summary>The notes shown above the settings.</summary>
		public IReadOnlyList<string> Notes => notes.Children.OfType<TextBlock>().Select(t => t.Text).ToList();

		/// <summary>The editor of a setting: a CheckBox for a Boolean, a ComboBox (items tagged with their ids) for an Enum, a multi-select ListBox (likewise) for an EnumArray, otherwise a TextBox.</summary>
		public Control Editor(string settingId) => editors[settingId].Editor;

		/// <summary>The Move up and Move down buttons of an ordered ObjectArray setting; empty for others.</summary>
		public IReadOnlyList<Button> MoveButtons(string settingId)
			=> parts.TryGetValue(settingId, out var list) ? list.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Button>()).Where(moveButtons.Contains).ToList() : Array.Empty<Button>();

		/// <summary>
		/// Moves the selected row of the ObjectArray setting <paramref name="settingId"/> up (-1) or down (+1) and keeps it
		/// selected; false when nothing is selected or the row is already at that end.
		/// </summary>
		public bool MoveSelectedRow(string settingId, int delta)
		{
			if (!(editors[settingId].Editor is DataGrid grid) || !(grid.SelectedItem is System.Data.DataRowView view))
				return false;
			System.Data.DataTable table = view.Row.Table;
			int from = table.Rows.IndexOf(view.Row);
			int to = from + delta;
			if (from < 0 || to < 0 || to >= table.Rows.Count)
				return false;
			object[] values = view.Row.ItemArray;
			table.Rows.RemoveAt(from);
			System.Data.DataRow moved = table.NewRow();
			moved.ItemArray = values;
			table.Rows.InsertAt(moved, to);
			grid.SelectedItem = ((System.Data.DataView)grid.ItemsSource).Cast<System.Data.DataRowView>().First(v => v.Row == moved);
			MarkUserChange();
			return true;
		}

		/// <summary>The text under a setting that says a change needs a restart.</summary>
		public static string RestartNote => WorkspaceTrust.Text("ExtensionSettings.RestartNote", "Takes effect after OpenDevelop restarts.");

		/// <summary>The restart note under the setting, or null.</summary>
		public TextBlock RestartNoteOf(string settingId) => restartNotes.TryGetValue(settingId, out TextBlock note) ? note : null;

		/// <summary>The link to the setting's help page, or null.</summary>
		public System.Windows.Documents.Hyperlink HelpLink(string settingId) => helpLinks.TryGetValue(settingId, out var link) ? link : null;

		readonly Dictionary<string, TextBlock> restartNotes = new();
		readonly Dictionary<string, System.Windows.Documents.Hyperlink> helpLinks = new();

		/// <summary>The action buttons under a setting, in order; empty when it has none.</summary>
		public IReadOnlyList<Button> ActionButtons(string settingId)
			=> actionButtons.Where(b => b.SettingId == settingId).Select(b => b.Button).ToList();

		/// <summary>The action buttons under a category heading (its shown path), in order; empty when it has none.</summary>
		public IReadOnlyList<Button> CategoryActionButtons(string heading)
			=> ActionButtons(CategoryKey(heading));

		/// <summary>
		/// Reads an external provider's values and then calls <see cref="ShowValues"/>; null when the values are at hand.
		/// </summary>
		public Func<CancellationToken, Task> ReadExternalValues { get; set; }

		public Task LoadOptionsAsync(CancellationToken cancellationToken)
		{
			if (ReadExternalValues != null)
				return ReadExternalValues(cancellationToken);
			ShowValues();
			return Task.CompletedTask;
		}

		/// <summary>Holds the caller while an external provider reads; <see cref="LoadOptionsAsync"/> does not.</summary>
		public void LoadOptions()
		{
			if (ReadExternalValues != null)
				SD.JoinableTaskFactory.Run(() => LoadOptionsAsync(CancellationToken.None));
			else
				ShowValues();
		}

		/// <summary>Shows the values <c>read</c> gives now, in place of any edits.</summary>
		public void ShowValues()
		{
			loading = true;
			try {
				LoadValues();
				foreach (string id in defaultItemLabels.Keys.ToList())
					SetDefaultItem(id, read(OpenDevelop.Extensibility.Settings.SettingsExtensibility.DefaultItemId(id)));
			} finally {
				loading = false;
			}
			HasUserChanges = false;
			ApplyRules();
		}

		void LoadValues()
		{
			foreach (var (setting, editor) in editors.Values)
				ShowValue(setting, editor, Effective(setting, read(setting.Id)));
		}

		/// <summary>Puts each declared default into its editor, to be stored like any other edit. A setting without one, and
		/// one that cannot be changed now, stays as it is.</summary>
		public void ResetToDefaults()
		{
			foreach (var (setting, editor) in editors.Values) {
				if (setting.DeclaredDefault != null && !(availability.TryGetValue(setting.Id, out var reported) && !reported.Enabled))
					ShowValue(setting, editor, Effective(setting, setting.DeclaredDefault));
			}
		}

		void ShowValue(SettingDescription setting, Control editor, string value)
		{
			if (editor is CheckBox box)
				box.IsChecked = value == "True";
			else if (editor is PasswordBox secret)
				secret.Password = value;
			else if (editor is DataGrid table)
				FillTable(setting, table, value);
			else if (editor is ListBox list) {
				var selected = new HashSet<string>(Items(value) ?? Array.Empty<string>(), StringComparer.Ordinal);
				// Selecting an entry adds it and clearing one removes it, so each follows its own flag.
				foreach (ListBoxItem item in list.Items) {
					item.IsSelected = selected.Contains((string)item.Tag);
					item.IsEnabled = item.IsSelected ? setting.AllowRemovals != false : setting.AllowAdditions != false;
				}
			} else if (editor is ComboBox combo)
				combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == value);
			else if (setting.Kind == StringArrayKind) {
				loadedItems[setting.Id] = Items(value) ?? Array.Empty<string>();
				((TextBox)editor).Text = string.Join(Environment.NewLine, loadedItems[setting.Id]);
			}
			else
				((TextBox)editor).Text = value;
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
				case ObjectArrayKind:
					return stored != null && ReadObjects(setting, stored) is { } objects && ObjectsProblem(setting, objects) == null ? WriteObjects(setting, objects) : setting.Default;
				case EnumArrayKind:
					if (setting.ToleratesInvalidValues == true && stored != null && Items(stored) is { } kept) {
						// Stored ids that are no (longer an) entry are skipped, as the extension reads them.
						string[] valid = kept.Where(id => (setting.Choices ?? Array.Empty<SettingChoice>()).Any(c => c.Id == id)).Distinct(StringComparer.Ordinal).ToArray();
						return LengthProblem(setting, valid.Length) == null ? JsonSerializer.Serialize(valid) : setting.Default;
					}
					return stored != null && Items(stored) is { } chosen && chosen.All(id => (setting.Choices ?? Array.Empty<SettingChoice>()).Any(c => c.Id == id))
						&& chosen.Distinct(StringComparer.Ordinal).Count() == chosen.Length && LengthProblem(setting, chosen.Length) == null ? JsonSerializer.Serialize(chosen) : setting.Default;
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

		// Why a list of this many items breaks the setting's length limits, or null.
		static string LengthProblem(SettingDescription setting, int count)
			=> count < (setting.MinArrayLength ?? 0) || count > setting.MaxArrayLength
				? setting.MaxArrayLength is { } most ? T("WrongCount", "it takes {0} to {1} items, not {2}", setting.MinArrayLength ?? 0, most, count)
					: T("TooFewItems", "it takes at least {0} items, not {1}", setting.MinArrayLength ?? 0, count)
				: null;

		// Why a list breaks the setting's item rules, or null.
		static string ItemProblem(SettingDescription setting, string[] items)
		{
			if (LengthProblem(setting, items.Length) is { } lengthProblem)
				return lengthProblem;
			int min = setting.MinStringLength ?? 0;
			OpenDevelop.Extensibility.Settings.SettingStringFormat? format = Format(setting);
			foreach (string item in items) {
				if (format is { } f && !f.Accepts(item))
					return T("WrongFormat", "\"{0}\" is not in the {1} format", item, f.Name);
				if (item.Length < min || item.Length > setting.MaxStringLength)
					return setting.MaxStringLength is { } longest ? T("WrongLength", "\"{0}\" is not {1} to {2} characters long", item, min, longest) : T("TooShort", "\"{0}\" has fewer than {1} characters", item, min);
			}
			if (setting.UniqueItems == true && items.Distinct(StringComparer.Ordinal).Count() != items.Length)
				return T("NotUnique", "the items are not unique");
			return null;
		}

		// An ObjectArray editor: one column per item property, booleans as check boxes and enums as drop-downs of their entries.
		DataGrid ObjectArrayGrid(SettingDescription setting)
		{
			var grid = new DataGrid {
				Margin = new Thickness(0, 4, 0, 4), AutoGenerateColumns = false,
				CanUserAddRows = setting.AllowAdditions != false, CanUserDeleteRows = setting.AllowRemovals != false,
				MinHeight = 80, HeadersVisibility = DataGridHeadersVisibility.Column,
			};
			var columnProperties = new Dictionary<DataGridColumn, SettingDescription>();
			if ((setting.ItemProperties ?? Array.Empty<SettingDescription>()).Any(p => p.Messages is { Length: > 0 })) {
				// The notes of the current cell's property that hold for its row, as the table's tooltip; none clears it.
				grid.CurrentCellChanged += (_, _) => {
					grid.ToolTip = grid.CurrentCell.Column is { } current && columnProperties.TryGetValue(current, out SettingDescription currentProperty)
						&& grid.CurrentCell.Item is System.Data.DataRowView row && ItemMessages(currentProperty, row) is { Count: > 0 } notes
						? string.Join(Environment.NewLine, notes) : null;
				};
			}
			foreach (SettingDescription property in setting.ItemProperties ?? Array.Empty<SettingDescription>()) {
				string header = ICSharpCode.Core.StringParser.Parse(property.DisplayName ?? property.Id);
				var binding = new System.Windows.Data.Binding("[" + property.Id + "]");
				DataGridColumn column;
				if (property.Kind == BooleanKind) {
					column = new ThemedCheckBoxColumn { Binding = binding };
				} else if (property.Kind == EnumKind && property.AllowsFreeformInput == true) {
					column = new DataGridTextColumn { Binding = binding };
				} else if (property.Kind == EnumKind) {
					column = new DataGridComboBoxColumn {
						ItemsSource = (property.Choices ?? Array.Empty<SettingChoice>()).Select(c => new SettingChoice(c.Id, ICSharpCode.Core.StringParser.Parse(c.DisplayName ?? c.Id))).ToArray(),
						SelectedValuePath = nameof(SettingChoice.Id), DisplayMemberPath = nameof(SettingChoice.DisplayName), SelectedValueBinding = binding,
					};
				} else {
					column = new DataGridTextColumn { Binding = binding };
				}
				string hint = property.Example != null ? T("Example", "Example: {0}", property.Example)
					: property.Kind == EnumKind && property.AllowsFreeformInput == true
						? T("ForExample", "For example: {0}", string.Join(", ", (property.Choices ?? Array.Empty<SettingChoice>()).Select(c => c.Id))) : null;
				column.Header = hint == null ? header : new TextBlock { Text = header, ToolTip = hint };
				// Without item editing or additions the table is fixed; while additions are allowed its cells stay editable so a new row can be filled in.
				column.IsReadOnly = property.ReadOnly == true || (setting.AllowItemEditing == false && setting.AllowAdditions == false);
				grid.Columns.Add(column);
				columnProperties[column] = property;
				if (setting.AllowItemEditing == false && setting.AllowAdditions != false && !column.IsReadOnly) {
					// Items cannot be edited but can be added: only the row being added is editable, not the existing ones.
					grid.BeginningEdit += (_, e) => {
						if (e.Column == column && e.Row?.Item is System.Data.DataRowView row && ExistingItemLocked(setting, row))
							e.Cancel = true;
					};
				}
				if (Rule(property.EnabledWhen) is { } enabledWhen) {
					// An item property's rule reads that row's values (and, for other ids, the page's): an edit it refuses is cancelled.
					grid.BeginningEdit += (_, e) => {
						if (e.Column == column && e.Row?.Item is System.Data.DataRowView row && !ItemRuleHolds(enabledWhen, row))
							e.Cancel = true;
					};
				}
				if (property.Id == setting.InitialFocusProperty) {
					// A new row starts editing in this column rather than the first.
					grid.InitializingNewItem += (_, e) => grid.Dispatcher.BeginInvoke(new Action(() => {
						grid.CurrentCell = new DataGridCellInfo(e.NewItem, column);
						grid.BeginEdit();
					}), System.Windows.Threading.DispatcherPriority.Background);
				}
			}
			return grid;
		}

		bool ItemRuleHolds(OpenDevelop.Extensibility.Settings.SettingRule rule, System.Data.DataRowView row)
			=> rule.Evaluate(id => row.Row.Table.Columns.Contains(id) ? (row[id] is DBNull or null ? null : Invariant(row[id])) : CurrentValue(id),
				Environment.GetEnvironmentVariable);

		List<string> ItemMessages(SettingDescription property, System.Data.DataRowView row)
			=> (property.Messages ?? Array.Empty<SettingMessageDescription>())
				.Where(m => m?.Text != null && (Rule(m.VisibleWhen) is not { } rule || ItemRuleHolds(rule, row)))
				.Select(m => ICSharpCode.Core.StringParser.Parse(m.Text)).ToList();

		/// <summary>The notes of item property <paramref name="propertyId"/> shown for row <paramref name="rowIndex"/> of an ObjectArray setting.</summary>
		public IReadOnlyList<string> ItemPropertyMessages(string settingId, int rowIndex, string propertyId)
		{
			var (setting, editor) = editors[settingId];
			var row = (System.Data.DataRowView)((System.Data.DataView)((DataGrid)editor).ItemsSource)[rowIndex];
			return ItemMessages(setting.ItemProperties.Single(p => p.Id == propertyId), row);
		}

		/// <summary>Whether the item property <paramref name="propertyId"/> of row <paramref name="rowIndex"/> of an ObjectArray
		/// setting can be edited now, as its EnabledWhen rule says.</summary>
		public bool ItemPropertyEnabled(string settingId, int rowIndex, string propertyId)
		{
			var (setting, editor) = editors[settingId];
			SettingDescription property = setting.ItemProperties.Single(p => p.Id == propertyId);
			var row = (System.Data.DataRowView)((System.Data.DataView)((DataGrid)editor).ItemsSource)[rowIndex];
			if (property.ReadOnly != true && ExistingItemLocked(setting, row))
				return false;
			return Rule(property.EnabledWhen) is not { } rule || ItemRuleHolds(rule, row);
		}

		// VS's AllowItemEditing = false with additions allowed: a row already in the list is fixed; the one being added is not.
		static bool ExistingItemLocked(SettingDescription setting, System.Data.DataRowView row)
			=> setting.AllowItemEditing == false && setting.AllowAdditions != false && !row.IsNew;

		// Shows the items of a (valid) stored list; a new row starts with every property's default.
		static void FillTable(SettingDescription setting, DataGrid grid, string json)
		{
			var table = new System.Data.DataTable();
			foreach (SettingDescription property in setting.ItemProperties ?? Array.Empty<SettingDescription>()) {
				var column = table.Columns.Add(property.Id, property.Kind == BooleanKind ? typeof(bool) : typeof(string));
				column.DefaultValue = NewRowDefault(property, Environment.GetEnvironmentVariable);
			}
			foreach (object[] row in ReadObjects(setting, json) ?? new List<object[]>())
				table.Rows.Add(row.Select(v => v is bool b ? (object)b : Invariant(v)).ToArray());
			grid.ItemsSource = table.DefaultView;
		}

		// What a new row's cell starts with: the property's environment variable when it holds a valid value, else its default.
		internal static object NewRowDefault(SettingDescription property, Func<string, string> environment)
		{
			string text = string.IsNullOrEmpty(property.EnvironmentVariableDefault) ? null : environment(property.EnvironmentVariableDefault);
			object typed = string.IsNullOrEmpty(text) ? null
				: property.Kind == BooleanKind ? (bool.TryParse(text.Trim(), out bool b) ? b : null)
				: Cell(property, text);
			if (typed != null)
				return typed is bool flag ? flag : Invariant(typed);
			return property.Kind == BooleanKind ? property.Default == "True" : property.Default;
		}

		static string Invariant(object value) => value switch {
			int i => i.ToString(CultureInfo.InvariantCulture),
			decimal d => d.ToString(CultureInfo.InvariantCulture),
			bool b => b ? "True" : "False",
			_ => (string)value,
		};

		// A cell (or a stored JSON value) as the property's typed value - bool, int, decimal or string - or null when invalid.
		static object Cell(SettingDescription property, object value)
		{
			string text = value switch {
				string s => s,
				JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
				JsonElement { ValueKind: JsonValueKind.Number } e => e.GetRawText(),
				_ => null,
			};
			switch (property.Kind) {
				case BooleanKind:
					return value switch {
						bool b => b,
						JsonElement { ValueKind: JsonValueKind.True } => true,
						JsonElement { ValueKind: JsonValueKind.False } => false,
						_ => null,
					};
				case IntegerKind:
					return value is not JsonElement { ValueKind: JsonValueKind.String }
						&& int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && InRange(property, i) ? i : null;
				case DecimalKind:
					if (value is JsonElement { ValueKind: JsonValueKind.String })
						return null;
					return (decimal.TryParse(text?.Trim(), DecimalStyle, CultureInfo.InvariantCulture, out decimal d)
						|| value is string && decimal.TryParse(text?.Trim(), DecimalStyle, CultureInfo.CurrentCulture, out d)) && InRange(property, d) ? d : null;
				case EnumKind:
					return value is not JsonElement { ValueKind: JsonValueKind.Number } && text != null
						&& ((property.Choices ?? Array.Empty<SettingChoice>()).Any(c => c.Id == text) || (property.AllowsFreeformInput == true && text.Length > 0)) ? text : null;
				default:
					if (value is JsonElement { ValueKind: JsonValueKind.Number } || text == null)
						return null;
					return ItemProblem(property, new[] { text }) == null && (Format(property) is not { } format || format.Accepts(text)) ? text : null;
			}
		}

		// The stored items as typed rows in the declared property order (a missing member takes its default), or null when invalid.
		static List<object[]> ReadObjects(SettingDescription setting, string json)
		{
			SettingDescription[] properties = setting.ItemProperties ?? Array.Empty<SettingDescription>();
			try {
				using JsonDocument document = JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != JsonValueKind.Array)
					return null;
				var rows = new List<object[]>();
				foreach (JsonElement item in document.RootElement.EnumerateArray()) {
					if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Any(m => !properties.Any(p => p.Id == m.Name)))
						return null;
					var row = new object[properties.Length];
					for (int c = 0; c < properties.Length; c++) {
						object value = item.TryGetProperty(properties[c].Id, out JsonElement member) ? Cell(properties[c], member)
							: Cell(properties[c], properties[c].Kind == BooleanKind ? (object)(properties[c].Default == "True") : properties[c].Default);
						if (value == null)
							return null;
						row[c] = value;
					}
					rows.Add(row);
				}
				return rows;
			} catch (JsonException) {
				return null;
			}
		}

		static string ObjectsProblem(SettingDescription setting, List<object[]> rows)
			=> LengthProblem(setting, rows.Count) ?? PropertyUniquenessProblem(setting, rows) ?? (setting.UniqueItems == true && rows.Select(r => string.Join("\u0001", r.Select(Invariant))).Distinct(StringComparer.Ordinal).Count() != rows.Count
				? T("NotUnique", "the items are not unique") : null);

		// Why two rows share a value of an item property that must be unique, or null.
		static string PropertyUniquenessProblem(SettingDescription setting, List<object[]> rows)
		{
			SettingDescription[] properties = setting.ItemProperties ?? Array.Empty<SettingDescription>();
			for (int c = 0; c < properties.Length; c++) {
				if (properties[c].Uniqueness == null)
					continue;
				StringComparer comparer = properties[c].Uniqueness == "caseInsensitive" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
				int column = c;
				if (rows.Select(r => Invariant(r[column])).Distinct(comparer).Count() != rows.Count)
					return T("SameValue", "two items have the same {0}", ICSharpCode.Core.StringParser.Parse(properties[c].DisplayName ?? properties[c].Id));
			}
			return null;
		}

		// The same JSON the extension's setting writes: one object per item, members in the declared order.
		static string WriteObjects(SettingDescription setting, List<object[]> rows)
		{
			using var buffer = new System.IO.MemoryStream();
			using (var writer = new Utf8JsonWriter(buffer)) {
				writer.WriteStartArray();
				foreach (object[] row in rows) {
					writer.WriteStartObject();
					for (int c = 0; c < row.Length; c++) {
						writer.WritePropertyName(setting.ItemProperties[c].Id);
						switch (row[c]) {
							case bool b: writer.WriteBooleanValue(b); break;
							case int i: writer.WriteNumberValue(i); break;
							case decimal d: writer.WriteNumberValue(d); break;
							default: writer.WriteStringValue((string)row[c]); break;
						}
					}
					writer.WriteEndObject();
				}
				writer.WriteEndArray();
			}
			return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
		}

		// The setting's format (shared with the extension's own checks), or null for free text and unknown names.
		static OpenDevelop.Extensibility.Settings.SettingStringFormat? Format(SettingDescription setting)
			=> OpenDevelop.Extensibility.Settings.SettingStringFormat.FromName(setting.Format);

		/// <summary>
		/// Why a value of a <c>path:</c> format names no existing file or folder of its kind, or null. A relative path is not
		/// checked, because only the extension knows what it is relative to.
		/// </summary>
		internal static string PathProblem(string format, string path)
		{
			if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path))
				return null;
			return format switch {
				"path:file" when !System.IO.File.Exists(path) => T("NoFile", "the file \"{0}\" does not exist", path),
				"path:folder" when !System.IO.Directory.Exists(path) => T("NoFolder", "the folder \"{0}\" does not exist", path),
				"path:fileOrFolder" when !System.IO.Path.Exists(path) => T("NoFileOrFolder", "\"{0}\" does not exist", path),
				_ => null,
			};
		}

		static bool InRange(SettingDescription setting, decimal value) => !(value < setting.DecimalMinimum) && !(value > setting.DecimalMaximum);

		/// <summary>
		/// Writes every setting; refuses (and writes nothing) while an integer field holds no integer in its range. Holds
		/// the caller while an external provider writes; <see cref="SaveOptionsAsync"/> does not.
		/// </summary>
		public bool SaveOptions()
		{
			if (writeBatch != null)
				return SD.JoinableTaskFactory.Run(SaveOptionsAsync);
			if (EnteredValues() is not { } values)
				return false;
			Write(values);
			return true;
		}

		public async Task<bool> SaveOptionsAsync()
		{
			if (writeBatch == null)
				return SaveOptions();
			if (EnteredValues() is not { } values)
				return false;
			// An external provider stores only what changed from what it reported.
			var changed = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var (id, value) in values) {
				if ((!availability.TryGetValue(id, out var reported) || reported.Enabled) && value != read(id))
					changed[id] = value;
			}
			if (changed.Count == 0)
				return true;
			string[] refused = await writeBatch(changed) ?? Array.Empty<string>();
			if (refused.Length > 0) {
				warn(string.Join(Environment.NewLine, refused));
				return false;
			}
			return true;
		}

		/// <summary>A text of the page itself in the user's language; numbers in it as the settings are stored.</summary>
		static string T(string name, string english, params object[] values)
			=> values.Length == 0 ? LanguageServices.ResourceText.Get("ExtensionSettings." + name, english)
				: string.Format(CultureInfo.InvariantCulture, LanguageServices.ResourceText.Get("ExtensionSettings." + name, english), values);

		// "Name: why not."
		void Refuse(SettingDescription setting, string why)
			=> warn(T("Refused", "{0}: {1}.", ICSharpCode.Core.StringParser.Parse(setting.DisplayName ?? string.Empty), why));

		/// <summary>The stored text of every setting as entered; null, after a warning, when one of them is not valid.</summary>
		List<(string Id, string Value)> EnteredValues()
		{
			var values = new List<(string Id, string Value)>();
			foreach (var (setting, editor) in editors.Values) {
				switch (editor) {
					case CheckBox box:
						values.Add((setting.Id, box.IsChecked == true ? "True" : "False"));
						break;
					case TextBox text when setting.Kind == IntegerKind:
						if (!int.TryParse(text.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) {
							Refuse(setting, T("NotWhole", "\"{0}\" is not a whole number", text.Text));
							return null;
						}
						if (!InRange(setting, number)) {
							Refuse(setting, T("OutOfRange", "{0} is outside {1} to {2}", number, (object)setting.Minimum ?? "...", (object)setting.Maximum ?? "..."));
							return null;
						}
						values.Add((setting.Id, number.ToString(CultureInfo.InvariantCulture)));
						break;
					case TextBox text when setting.Kind == DecimalKind:
						// The invariant culture, as stored; the user's own decimal separator is accepted too.
						if (!decimal.TryParse(text.Text.Trim(), DecimalStyle, CultureInfo.InvariantCulture, out decimal amount)
							&& !decimal.TryParse(text.Text.Trim(), DecimalStyle, CultureInfo.CurrentCulture, out amount)) {
							Refuse(setting, T("NotNumber", "\"{0}\" is not a number", text.Text));
							return null;
						}
						if (!InRange(setting, amount)) {
							Refuse(setting, T("OutOfRange", "{0} is outside {1} to {2}", amount, (object)setting.DecimalMinimum ?? "...", (object)setting.DecimalMaximum ?? "..."));
							return null;
						}
						values.Add((setting.Id, amount.ToString(CultureInfo.InvariantCulture)));
						break;
					case TextBox text when setting.Kind == StringArrayKind:
						// One item per line; blank lines are not items.
						string[] loaded = loadedItems.TryGetValue(setting.Id, out var known) ? known : Array.Empty<string>();
						string[] lines = text.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
						if ((ItemProblem(setting, lines) ?? ChangeProblem(setting, loaded, lines)) is { } problem) {
							Refuse(setting, problem);
							return null;
						}
						if (lines.Except(loaded).Select(line => PathProblem(setting.Format, line)).FirstOrDefault(p => p != null) is { } itemPathProblem) {
							Refuse(setting, itemPathProblem);
							return null;
						}
						values.Add((setting.Id, JsonSerializer.Serialize(lines)));
						break;
					case DataGrid table:
						table.CommitEdit(DataGridEditingUnit.Row, true);
						var rows = new List<object[]>();
						foreach (System.Data.DataRowView view in (table.ItemsSource as System.Data.DataView)?.Cast<System.Data.DataRowView>() ?? Enumerable.Empty<System.Data.DataRowView>()) {
							var row = new object[setting.ItemProperties.Length];
							for (int c = 0; c < row.Length; c++) {
								SettingDescription property = setting.ItemProperties[c];
								object cell = view[property.Id];
								if (Cell(property, cell is System.DBNull ? (property.Kind == BooleanKind ? (object)(property.Default == "True") : property.Default) : cell) is not { } typed) {
									Refuse(setting, T("WrongValue", "{0} \"{1}\" is not a valid value", ICSharpCode.Core.StringParser.Parse(property.DisplayName ?? property.Id), cell));
									return null;
								}
								row[c] = typed;
							}
							rows.Add(row);
						}
						if (ObjectsProblem(setting, rows) is { } objectsProblem) {
							Refuse(setting, objectsProblem);
							return null;
						}
						values.Add((setting.Id, WriteObjects(setting, rows)));
						break;
					case ListBox list:
						// The selected entries in the declared order.
						string[] chosen = list.Items.Cast<ListBoxItem>().Where(i => i.IsSelected).Select(i => (string)i.Tag).ToArray();
						if (LengthProblem(setting, chosen.Length) is { } chosenProblem) {
							Refuse(setting, chosenProblem);
							return null;
						}
						values.Add((setting.Id, JsonSerializer.Serialize(chosen)));
						break;
					case ComboBox combo:
						values.Add((setting.Id, (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? setting.Default));
						break;
					case TextBox text when Format(setting) is { } format && !format.Accepts(text.Text):
						Refuse(setting, T("WrongFormat", "\"{0}\" is not in the {1} format", text.Text, format.Name));
						return null;
					case TextBox text when PathProblem(setting.Format, text.Text) is { } pathProblem && text.Text != read(setting.Id):
						// Only a path typed now: one that has gone missing since must not keep the other settings from being saved.
						Refuse(setting, pathProblem);
						return null;
					case TextBox text:
						values.Add((setting.Id, text.Text));
						break;
					case PasswordBox secret:
						values.Add((setting.Id, secret.Password));
						break;
				}
			}
			return values;
		}

		void Write(List<(string Id, string Value)> values)
		{
			// Unchanged values are not written, so an untouched setting keeps following its default.
			foreach (var (id, value) in values) {
				if (value != Effective(editors[id].Setting, read(id)) || read(id) != null)
					write(id, value);
			}
			foreach (var (id, picked) in defaultItems) {
				string key = OpenDevelop.Extensibility.Settings.SettingsExtensibility.DefaultItemId(id);
				if (picked != read(key))
					write(key, picked);
			}
		}
	}
}
