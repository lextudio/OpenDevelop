using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.AvalonEdit.AddIn.Options
{
	/// <summary>
	/// Edits the per-item colours of one custom syntax theme (<see cref="CustomSyntaxTheme.Overrides"/>): for each display
	/// item, a foreground ("#RRGGBB", empty for the theme's own) and bold. OK saves them with
	/// <see cref="CustomSyntaxThemes.SetOverrides"/>.
	/// </summary>
	public sealed class SyntaxThemeColoursDialog : Window
	{
		readonly CustomSyntaxTheme theme;
		readonly List<Row> rows = new();

		sealed class Row
		{
			public string Item;
			public TextBox Colour;
			public CheckBox Bold;
			public Border Swatch;
			public string ThemeColour;
		}

		public SyntaxThemeColoursDialog(CustomSyntaxTheme theme)
		{
			this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
			Title = StringParser.Format("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.EditorTitle}", theme.Name);
			Width = 560;
			Height = 620;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ShowInTaskbar = false;
			Owner = DialogOwner.ActiveOr(SD.Workbench?.MainWindow);

			var textMate = ThemeOf(theme);
			var grid = new Grid { Margin = new Thickness(8) };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			AddRow(grid, Header("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Item}"), null,
				Header("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Foreground}"), Header("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Bold}"), null);

			foreach (string item in VSSettingsThemeImporter.TokenItems.Select(t => t.Item).Distinct()) {
				var current = theme.Overrides[item] as JsonObject;
				var row = new Row {
					Item = item,
					ThemeColour = textMate == null ? null : TextMateColour(textMate, item),
					Colour = new TextBox { Text = (string)current?["foreground"] ?? string.Empty, Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center },
					Bold = new CheckBox { IsChecked = ((string)current?["fontStyle"])?.Contains("bold", StringComparison.OrdinalIgnoreCase) == true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) },
					Swatch = new Border { Width = 18, Height = 18, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center },
				};
				row.Colour.TextChanged += (s, e) => UpdateSwatch(row);
				var reset = new Button { Content = StringParser.Parse("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Reset}"), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(2) };
				reset.Click += (s, e) => { row.Colour.Text = string.Empty; row.Bold.IsChecked = false; };
				UpdateSwatch(row);
				rows.Add(row);
				AddRow(grid, new TextBlock { Text = item, VerticalAlignment = VerticalAlignment.Center }, row.Swatch, row.Colour, row.Bold, reset);
			}

			var ok = new Button { Content = StringParser.Parse("${res:Global.OKButtonText}"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0) };
			ok.Click += (s, e) => Save();
			var cancel = new Button { Content = StringParser.Parse("${res:Global.CancelButtonText}"), IsCancel = true, MinWidth = 80 };
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
			buttons.Children.Add(ok);
			buttons.Children.Add(cancel);

			var dock = new DockPanel();
			DockPanel.SetDock(buttons, Dock.Bottom);
			dock.Children.Add(buttons);
			dock.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
			Content = dock;
		}

		static TextBlock Header(string text) => new TextBlock { Text = StringParser.Parse(text), FontWeight = FontWeights.Bold, Margin = new Thickness(2, 0, 2, 4) };

		static void AddRow(Grid grid, UIElement name, UIElement swatch, UIElement colour, UIElement bold, UIElement reset)
		{
			int index = grid.RowDefinitions.Count;
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			UIElement[] cells = { name, swatch, colour, bold, reset };
			for (int column = 0; column < cells.Length; column++) {
				if (cells[column] == null)
					continue;
				Grid.SetRow(cells[column], index);
				Grid.SetColumn(cells[column], column);
				grid.Children.Add(cells[column]);
			}
		}

		// The swatch shows the colour typed, else the theme's own (the text box then shows it as a hint).
		static void UpdateSwatch(Row row)
		{
			string text = row.Colour.Text.Trim();
			var brush = SemanticTokenPalette.ParseBrush(text.Length == 0 ? row.ThemeColour : text);
			row.Swatch.Background = brush ?? Brushes.Transparent;
			row.Colour.ToolTip = text.Length == 0 && row.ThemeColour != null ? row.ThemeColour : null;
			row.Colour.BorderBrush = text.Length == 0 || brush != null ? ThemeBrush.Get(SystemColors.ControlDarkBrushKey) : Brushes.Red;
		}

		void Save()
		{
			var overrides = new JsonObject();
			foreach (var row in rows) {
				string text = row.Colour.Text.Trim();
				if (text.Length > 0 && SemanticTokenPalette.ParseBrush(text) == null) {
					SD.MessageService.ShowError(StringParser.Format("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.InvalidColour}", text, row.Item));
					row.Colour.Focus();
					return;
				}
				var settings = OverrideSettings(text, row.Bold.IsChecked == true);
				if (settings != null)
					overrides[row.Item] = settings;
			}
			CustomSyntaxThemes.SetOverrides(theme.Id, overrides);
			DialogResult = true;
		}

		/// <summary>The stored override of one item; null when it keeps the theme's colour and weight.</summary>
		internal static JsonObject OverrideSettings(string foreground, bool bold)
		{
			var settings = new JsonObject();
			if (!string.IsNullOrWhiteSpace(foreground))
				settings["foreground"] = foreground.Trim().ToUpperInvariant();
			if (bold)
				settings["fontStyle"] = "bold";
			return settings.Count == 0 ? null : settings;
		}

		static TextMateSharp.Themes.Theme ThemeOf(CustomSyntaxTheme theme)
		{
			try {
				// Without the overrides, so each row can show the colour it falls back to.
				var plain = new CustomSyntaxTheme(theme.Id, theme.Name, theme.BaseTheme, theme.Dark, theme.TokenColors, theme.Colors, theme.SemanticTokenColors);
				var raw = CustomSyntaxThemes.ToRawTheme(CustomSyntaxThemes.Flatten(plain, out var baseTheme));
				return TextMateGrammarService.GetTheme(new SyntaxThemeSelection("dialog", baseTheme, raw));
			} catch (Exception ex) {
				LoggingService.Warn("Cannot read the syntax theme " + theme.Name + ": " + ex.Message);
				return null;
			}
		}

		// The colour the theme, before this item's own override, gives the item's first scope.
		string TextMateColour(TextMateSharp.Themes.Theme textMate, string item)
		{
			string scope = VSSettingsThemeImporter.TokenItems.First(t => t.Item == item).Scopes[0];
			var rule = SemanticTokenPalette.MatchRule(textMate, scope);
			if (rule == null && item == "Excluded Code")
				return "#808080"; // what the editor shows then
			return rule == null ? null : textMate.GetColor(rule.foreground);
		}
	}
}
