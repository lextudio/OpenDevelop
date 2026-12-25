// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

[Flags]
public enum FontValueStyles { Regular = 0, Bold = 1, Italic = 2, Underline = 4, Strikeout = 8 }

/// <summary>A Windows Forms <c>Font</c> as the designer writes it: "Arial, 12px, Bold, Italic". The size is in points when it
/// names no unit; the units are those of System.Drawing's own converter.</summary>
public sealed record FontValue(string Family, double Size, string Unit, FontValueStyles Styles)
{
	/// <summary>The unit suffixes, the default one first.</summary>
	public static IReadOnlyList<string> Units { get; } = new[] { "pt", "px", "in", "mm", "doc", "world", "display" };

	/// <summary>Reads the text; null when it is not a font.</summary>
	public static FontValue? Parse(string? text)
	{
		// The style can be several names, so everything after the size belongs to it.
		var parts = (text ?? "").Split(new[] { ',' }, 3).Select(part => part.Trim()).ToArray();
		if (parts.Length < 2) return null;
		var styles = FontValueStyles.Regular;
		foreach (var name in parts.Length < 3 ? Array.Empty<string>() : parts[2].Split(','))
			if (Enum.GetNames(typeof(FontValueStyles)).FirstOrDefault(known => known.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } known)
				styles |= (FontValueStyles)Enum.Parse(typeof(FontValueStyles), known);
			else
				return null;
		return Create(parts[0], parts[1], styles);
	}

	/// <summary>A font of what was typed; null without a family and a positive size. A size that names no unit
	/// ("14.5px" does) gets the given one, by default points.</summary>
	public static FontValue? Create(string? family, string? size, FontValueStyles styles, string? defaultUnit = null)
	{
		var text = size?.Trim() ?? "";
		var unit = Units.FirstOrDefault(suffix => text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
		if (unit != null) text = text.Substring(0, text.Length - unit.Length);
		return family?.Trim() is { Length: > 0 } name && !name.Contains(',')
			&& float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 && !float.IsInfinity(number)
				? new FontValue(name, double.Parse(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), unit ?? defaultUnit ?? Units[0], styles) : null;
	}

	/// <summary>The size with its unit, which points do without: "12", "14.5px".</summary>
	public string SizeText => Size.ToString(CultureInfo.InvariantCulture) + (Unit == Units[0] ? "" : Unit);

	public override string ToString() => $"{Family}, {SizeText}, {Styles}";
}

/// <summary>
/// A Properties-pad row for a Windows Forms <c>Font</c>: the row's own text editor and a button that puts two lines in its place:
/// the installed families, each written in itself, then the size (with its unit when that is not points) and the four styles. The
/// design surface shows the result, so the row has no sample. A pick from a list and a style are committed at once; a typed family
/// or size on Enter and when the focus leaves the row. A commit replaces the row, so which rows are unfolded is remembered by
/// property name. Over the pad's whole width it has no button, and the size stands beside the family.
/// </summary>
public sealed class FontValueEditor : DockPanel
{
	static readonly HashSet<string> unfolded = new(StringComparer.Ordinal);
	static readonly string[] sizes = { "8", "8.25", "9", "9.75", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48", "72" };

	readonly Func<string?> read;
	readonly Action<string> commit;
	readonly Panel panel;
	readonly FrameworkElement? textEditor;
	bool showing;

	/// <param name="textEditor">The row's own editor; null for the editor over the pad's whole width.</param>
	/// <param name="read">The committed text; null when several selected objects differ.</param>
	/// <param name="commit">Writes a changed text.</param>
	public FontValueEditor(string propertyName, FrameworkElement? textEditor, Func<string?> read, Action<string> commit)
	{
		(this.read, this.commit, this.textEditor) = (read, commit, textEditor);
		LastChildFill = true;
		Toggle = new ToggleButton {
			Content = "Aa", MinWidth = 22, Padding = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Top,
			ToolTip = DesignerText.Get("Designer.Properties.Font.Choose", "Choose the font"), IsChecked = textEditor == null || unfolded.Contains(propertyName)
		};
		Family = Combo(DesignerText.Get("Designer.Properties.Font.Family", "Family"));
		Family.MaxDropDownHeight = 360;
		LongDropDown.Prepare(Family);
		Family.ItemTemplate = FamilyTemplate();
		Family.DropDownOpened += (_, _) => {
			if (Family.ItemsSource != null) return;
			// Setting the list clears the text.
			var text = Family.Text;
			Family.ItemsSource = InstalledFamilies();
			Family.Text = text;
		};
		Size = Combo(DesignerText.Get("Designer.Properties.Font.Size", "Size. A number keeps the unit; 12pt, 14.5px or 5mm changes it"));
		Size.ItemsSource = sizes;
		Styles = new[] {
			Style("B", FontValueStyles.Bold, text => text.FontWeight = FontWeights.Bold), Style("I", FontValueStyles.Italic, text => text.FontStyle = FontStyles.Italic),
			Style("U", FontValueStyles.Underline, text => text.TextDecorations = TextDecorations.Underline), Style("S", FontValueStyles.Strikeout, text => text.TextDecorations = TextDecorations.Strikethrough)
		};
		var buttons = new StackPanel { Orientation = Orientation.Horizontal };
		foreach (var style in Styles) buttons.Children.Add(style);
		if (textEditor == null) {
			panel = new WideTextLayout(Family, Size, buttons);
		} else {
			var line = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
			buttons.Margin = new Thickness(4, 0, 0, 0);
			SetDock(buttons, Dock.Right);
			line.Children.Add(buttons);
			line.Children.Add(Size);
			panel = new StackPanel { Children = { Family, line } };
		}
		panel.KeyDown += OnPanelKeyDown;
		panel.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false && !Family.IsDropDownOpen && !Size.IsDropDownOpen) Commit(); };
		Toggle.Click += (_, _) => {
			if (Toggle.IsChecked == true) unfolded.Add(propertyName); else unfolded.Remove(propertyName);
			UpdatePanel();
		};
		if (textEditor == null) {
			Children.Add(panel);
		} else {
			SetDock(Toggle, Dock.Right);
			Children.Add(Toggle);
			Children.Add(new Grid { Children = { textEditor, panel } });
		}
		UpdatePanel();

		ComboBox Combo(string toolTip)
		{
			// Completing what is typed would commit a listed name instead of the text the user meant.
			var combo = new ComboBox { ToolTip = toolTip, IsEditable = true, IsTextSearchEnabled = false, MinWidth = 48 };
			combo.DropDownClosed += (_, _) => { if (combo.SelectedItem is string) Commit(); };
			return combo;
		}

		ToggleButton Style(string letter, FontValueStyles style, Action<TextBlock> write)
		{
			var text = new TextBlock { Text = letter };
			write(text);
			var button = new ToggleButton { Content = text, Tag = style, ToolTip = style.ToString(), MinWidth = 22, Margin = new Thickness(1, 0, 0, 0) };
			button.Click += (_, _) => Commit();
			return button;
		}
	}

	public ToggleButton Toggle { get; }
	public ComboBox Family { get; }
	public ComboBox Size { get; }
	/// <summary>Bold, italic, underline, strikeout.</summary>
	public IReadOnlyList<ToggleButton> Styles { get; }

	/// <summary>The families of this machine, which the design host draws with too, without the system's private ones (".SF NS").</summary>
	public static IReadOnlyList<string> InstalledFamilies()
		=> Fonts.SystemFontFamilies.Select(family => family.Source).Where(name => !name.Contains(',') && !name.StartsWith('.')).Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();

	static DataTemplate FamilyTemplate()
	{
		var text = new FrameworkElementFactory(typeof(TextBlock));
		text.SetBinding(TextBlock.TextProperty, new Binding());
		// A symbol font cannot write its own name.
		text.SetBinding(ToolTipProperty, new Binding());
		text.SetBinding(TextBlock.FontFamilyProperty, new Binding { Converter = FontSamples.NameToFamily });
		return new DataTemplate { VisualTree = text };
	}

	FontValue? Typed()
		=> FontValue.Create(Family.Text, Size.Text,
			Styles.Where(button => button.IsChecked == true).Aggregate(FontValueStyles.Regular, (styles, button) => styles | (FontValueStyles)button.Tag), FontValue.Parse(read())?.Unit);

	void UpdatePanel()
	{
		var unfold = Toggle.IsChecked == true;
		panel.Visibility = unfold ? Visibility.Visible : Visibility.Collapsed;
		if (textEditor != null) textEditor.Visibility = unfold ? Visibility.Collapsed : Visibility.Visible;
		Revert();
	}

	void Revert()
	{
		// Fonts that differ between selected objects leave the family and the size empty.
		var value = FontValue.Parse(read());
		showing = true;
		Family.Text = value?.Family ?? "";
		Size.Text = value?.SizeText ?? "";
		foreach (var button in Styles) button.IsChecked = value?.Styles.HasFlag((FontValueStyles)button.Tag) == true;
		showing = false;
	}

	/// <summary>Writes the chosen font when it is one and differs from the committed value. Otherwise shows that value again, except
	/// while several objects with different fonts are selected: their font is chosen step by step.</summary>
	public void Commit()
	{
		if (showing) return;
		var before = FontValue.Parse(read());
		if (Typed() is not { } font) {
			if (before != null) Revert();
		} else if (font != before) {
			commit(font.ToString());
		}
	}

	void OnPanelKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter) Commit();
		else if (e.Key == Key.Escape) Revert();
		else return;
		e.Handled = true;
	}
}

/// <summary>The font of any designer over the pad's whole width: the family and the size, then the styles.</summary>
public sealed class WideTextLayout : Grid
{
	public WideTextLayout(FrameworkElement family, FrameworkElement size, FrameworkElement styles)
	{
		ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
		ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 64 });
		RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		size.Margin = new Thickness(4, 0, 0, 0);
		SetColumn(size, 1);
		styles.Margin = new Thickness(0, 3, 0, 0);
		styles.HorizontalAlignment = HorizontalAlignment.Left;
		SetRow(styles, 1);
		SetColumnSpan(styles, 2);
		Children.Add(family);
		Children.Add(size);
		Children.Add(styles);
	}
}
