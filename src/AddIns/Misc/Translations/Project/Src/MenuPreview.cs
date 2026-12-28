using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using LeXtudio.Translation;

namespace ICSharpCode.Translations;

/// <summary>
/// Draws the menu that has an entry, with the translations as they are now, so that a translator sees what stands beside it. It is
/// made from the texts and the declared menus only; the program does not run. An access key that the menu has twice is marked, and a
/// click on an item goes to its entry.
/// </summary>
public sealed class MenuPreview : DockPanel
{
	static readonly Color Amber = Color.FromRgb(0xE3, 0xA0, 0x08), Accent = Color.FromRgb(0x33, 0x99, 0xFF);

	readonly TextBlock title = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 4) };
	readonly TextBlock keys = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 4) };
	readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
	readonly string caption, sameKey;

	/// <param name="caption">What stands above the menu.</param>
	/// <param name="sameKey">What is said about an access key that is there twice, with {0} for the keys.</param>
	public MenuPreview(string caption, string sameKey)
	{
		(this.caption, this.sameKey) = (caption, sameKey);
		SetDock(title, Dock.Top);
		SetDock(keys, Dock.Top);
		Children.Add(title);
		Children.Add(keys);
		Children.Add(scroller);
		Visibility = Visibility.Collapsed;
	}

	/// <summary>An item was clicked.</summary>
	public Action<TranslatorRow>? Go { get; init; }

	/// <summary>The items, for tests.</summary>
	internal IEnumerable<Button> Items => ((Panel)((Border)scroller.Content).Child).Children.OfType<Button>();
	internal string Keys => keys.Text;

	/// <summary>Shows a menu, or nothing without one.</summary>
	/// <param name="rowOf">The entry with a name, or null when the project has none.</param>
	public void Show(MenuPlace? menu, TranslatorRow? entry, Func<string, TranslatorRow?> rowOf)
	{
		Visibility = menu == null || entry == null ? Visibility.Collapsed : Visibility.Visible;
		if (menu == null || entry == null) return;

		var shown = menu.Entries.Select(e => (Entry: e, Row: e.Name.Length > 0 ? rowOf(e.Name) : null)).Select(e => (e.Entry, e.Row, Text: TextOf(e.Entry.Label, e.Row))).ToList();
		title.Text = string.Join(" \u203A ", menu.Titles.Select(t => RelatedEntries.WithoutAccessKey(TextOf(t, new MenuEntry("", t, "", true).Name is { Length: > 0 } name ? rowOf(name) : null))).Prepend(caption));
		var twice = shown.Select(e => KeyOf(e.Text)).Where(k => k != '\0').GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
		var own = KeyOf(shown.FirstOrDefault(e => e.Row == entry).Text ?? "");
		// Only what the translator can change here.
		keys.Text = twice.Contains(own) ? string.Format(sameKey, own) : "";
		keys.Visibility = keys.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

		Panel items = menu.IsBar ? new WrapPanel() : new StackPanel();
		FrameworkElement? selected = null;
		var separate = false;
		foreach (var (item, row, text) in shown) {
			if (item.Label.Length == 0) {
				separate = items.Children.Count > 0;
				continue;
			}
			if (separate && !menu.IsBar) items.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 3, 8, 3), Background = Tint(Colors.Gray, 0x70) });
			separate = false;
			var button = Item(item, row, text, row == entry, twice, menu.IsBar);
			if (row == entry) selected = button;
			items.Children.Add(button);
		}
		scroller.Content = new Border { Background = Tint(Colors.Gray, 0x18), BorderBrush = Tint(Colors.Gray, 0x80), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(3), Child = items, VerticalAlignment = VerticalAlignment.Top };
		scroller.UpdateLayout();
		selected?.BringIntoView();
	}

	Button Item(MenuEntry item, TranslatorRow? row, string text, bool selected, HashSet<char> twice, bool inBar)
	{
		var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
		var at = KeyAt(text);
		if (at < 0) label.Text = text.Replace("&&", "&");
		else {
			label.Inlines.Add(new Run(text[..at].Replace("&&", "&")));
			var key = new Run(text.Substring(at + 1, 1)) { TextDecorations = TextDecorations.Underline };
			if (twice.Contains(KeyOf(text))) (key.Background, key.FontWeight) = (Tint(Amber, 0x70), FontWeights.SemiBold);
			label.Inlines.Add(key);
			label.Inlines.Add(new Run(text[(at + 2)..].Replace("&&", "&")));
		}
		var line = new DockPanel();
		if (!inBar && (item.HasSubmenu || item.Shortcut.Length > 0)) {
			var right = new TextBlock { Text = item.HasSubmenu ? "\u203A" : item.Shortcut, Opacity = 0.7, Margin = new Thickness(16, 0, 0, 0) };
			SetDock(right, Dock.Right);
			line.Children.Add(right);
		}
		line.Children.Add(label);
		var button = new Button { Content = line, Template = RelatedDiagram.CardTemplate, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 2, 8, 3), BorderThickness = new Thickness(selected ? 1 : 0),
			Background = selected ? Tint(Accent, 0x38) : Brushes.Transparent, BorderBrush = selected ? Tint(Accent, 0xFF) : Tint(Colors.Gray, 0xA0), IsEnabled = row != null, ToolTip = row?.Source, Tag = row };
		// A button has a text colour of its own, which is not the theme's.
		button.SetBinding(Control.ForegroundProperty, new Binding { Source = this, Path = new PropertyPath(TextElement.ForegroundProperty) });
		AutomationProperties.SetName(button, RelatedEntries.WithoutAccessKey(text));
		button.Click += (_, _) => { if (row != null && !selected) Go?.Invoke(row); };
		return button;
	}

	static string TextOf(string label, TranslatorRow? row) => row == null ? label : row.Translation.Length > 0 ? row.Translation : row.Source;

	/// <summary>Where the "&amp;" before the access key is, or -1. "&amp;&amp;" is the character itself.</summary>
	static int KeyAt(string text)
	{
		for (var i = 0; i + 1 < text.Length; i++) {
			if (text[i] != '&') continue;
			if (text[i + 1] != '&') return i;
			i++;
		}
		return -1;
	}

	/// <summary>The access key in upper case, or '\0'.</summary>
	internal static char KeyOf(string text) => KeyAt(text) is >= 0 and var at ? char.ToUpperInvariant(text[at + 1]) : '\0';

	static SolidColorBrush Tint(Color color, byte alpha) => new(Color.FromArgb(alpha, color.R, color.G, color.B));
}
