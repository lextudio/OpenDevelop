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
		var unit = Units.FirstOrDefault(suffix => parts[1].EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
		var number = unit == null ? parts[1] : parts[1].Substring(0, parts[1].Length - unit.Length);
		var styles = FontValueStyles.Regular;
		foreach (var name in parts.Length < 3 ? Array.Empty<string>() : parts[2].Split(','))
			if (Enum.GetNames(typeof(FontValueStyles)).FirstOrDefault(known => known.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } known)
				styles |= (FontValueStyles)Enum.Parse(typeof(FontValueStyles), known);
			else
				return null;
		return Create(parts[0], number, unit ?? Units[0], styles);
	}

	/// <summary>A font of what was typed; null without a family and a positive size.</summary>
	public static FontValue? Create(string? family, string? size, string? unit, FontValueStyles styles)
		=> family?.Trim() is { Length: > 0 } name && !name.Contains(',') && unit != null && Units.Contains(unit)
			&& float.TryParse(size, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 && !float.IsInfinity(number)
				? new FontValue(name, double.Parse(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), unit, styles) : null;

	public string SizeText => Size.ToString(CultureInfo.InvariantCulture);

	public override string ToString() => $"{Family}, {SizeText}{(Unit == Units[0] ? "" : Unit)}, {Styles}";

	/// <summary>The size in WPF's device-independent pixels, for a sample.</summary>
	public double Pixels => Size * Unit switch { "pt" => 96 / 72.0, "in" => 96, "mm" => 96 / 25.4, "doc" => 96 / 300.0, "display" => 96 / 75.0, _ => 1 };
}

/// <summary>
/// A Properties-pad row for a Windows Forms <c>Font</c>: the row's own text editor and a button that unfolds, inside the row, the
/// installed families, each written in itself, the size and its unit, the four styles, and a sample that follows every choice (after
/// UnoPropertyGrid's font editors). A pick from a list and a style are committed at once; a typed family or size on Enter and when
/// the focus leaves the row. A commit replaces the row, so which rows are unfolded is remembered by property name.
/// </summary>
public sealed class FontValueEditor : DockPanel
{
	const double MaximumSampleSize = 32;
	static readonly HashSet<string> unfolded = new(StringComparer.Ordinal);
	static readonly string[] sizes = { "8", "8.25", "9", "9.75", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48", "72" };

	readonly Func<string?> read;
	readonly Action<string> commit;
	readonly Panel panel = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
	bool showing;

	/// <param name="read">The committed text; null when several selected objects differ.</param>
	/// <param name="commit">Writes a changed text.</param>
	public FontValueEditor(string propertyName, FrameworkElement textEditor, Func<string?> read, Action<string> commit)
	{
		(this.read, this.commit) = (read, commit);
		LastChildFill = true;
		Toggle = new ToggleButton {
			Content = "Aa", MinWidth = 22, Padding = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Top,
			ToolTip = "Choose the font", IsChecked = unfolded.Contains(propertyName)
		};
		Family = Combo("Family", editable: true);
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
		Size = Combo("Size", editable: true);
		Size.ItemsSource = sizes;
		Unit = Combo("Unit", editable: false);
		Unit.ItemsSource = FontValue.Units;
		Styles = new[] {
			Style("B", FontValueStyles.Bold, text => text.FontWeight = FontWeights.Bold), Style("I", FontValueStyles.Italic, text => text.FontStyle = FontStyles.Italic),
			Style("U", FontValueStyles.Underline, text => text.TextDecorations = TextDecorations.Underline), Style("S", FontValueStyles.Strikeout, text => text.TextDecorations = TextDecorations.Strikethrough)
		};
		var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
		foreach (var style in Styles) buttons.Children.Add(style);
		SetDock(buttons, Dock.Right);
		SetDock(Unit, Dock.Right);
		line.Children.Add(buttons);
		line.Children.Add(Unit);
		line.Children.Add(Size);
		var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(4, 2, 4, 2), MinHeight = 28, ClipToBounds = true, Child = Sample };
		frame.SetResourceReference(Border.BorderBrushProperty, SystemColors.GrayTextBrushKey);
		panel.Children.Add(Family);
		panel.Children.Add(line);
		panel.Children.Add(frame);
		panel.KeyDown += OnPanelKeyDown;
		panel.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false && !Family.IsDropDownOpen && !Size.IsDropDownOpen && !Unit.IsDropDownOpen) Commit(); };
		Toggle.Click += (_, _) => {
			if (Toggle.IsChecked == true) unfolded.Add(propertyName); else unfolded.Remove(propertyName);
			UpdatePanel();
		};
		SetDock(panel, Dock.Bottom);
		SetDock(Toggle, Dock.Right);
		Children.Add(panel);
		Children.Add(Toggle);
		Children.Add(textEditor);
		UpdatePanel();

		ComboBox Combo(string name, bool editable)
		{
			// Completing what is typed would commit a listed name instead of the text the user meant.
			var combo = new ComboBox { ToolTip = name, IsEditable = editable, IsTextSearchEnabled = false, MinWidth = 48 };
			combo.SelectionChanged += (_, _) => { if (!combo.IsDropDownOpen) UpdateSample(); };
			combo.DropDownClosed += (_, _) => { if (combo.SelectedItem is string) Commit(); };
			if (editable) combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdateSample()));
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
	public ComboBox Unit { get; }
	/// <summary>Bold, italic, underline, strikeout.</summary>
	public IReadOnlyList<ToggleButton> Styles { get; }
	public TextBlock Sample { get; } = new() { Text = "AaBbYyZz 123", VerticalAlignment = VerticalAlignment.Center };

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
		=> FontValue.Create(Family.Text, Size.Text, Unit.SelectedItem as string,
			Styles.Where(button => button.IsChecked == true).Aggregate(FontValueStyles.Regular, (styles, button) => styles | (FontValueStyles)button.Tag));

	void UpdatePanel()
	{
		panel.Visibility = Toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
		Revert();
	}

	void Revert()
	{
		// Fonts that differ between selected objects leave the family and the size empty.
		var value = FontValue.Parse(read());
		showing = true;
		Family.Text = value?.Family ?? "";
		Size.Text = value?.SizeText ?? "";
		Unit.SelectedItem = value?.Unit ?? FontValue.Units[0];
		foreach (var button in Styles) button.IsChecked = value?.Styles.HasFlag((FontValueStyles)button.Tag) == true;
		showing = false;
		UpdateSample();
		// The folded row shows the font too.
		if (value == null) return;
		if (FontSamples.CanWrite((string)Toggle.Content, value.Family, Sample.FontWeight, Sample.FontStyle)) Toggle.FontFamily = new FontFamily(value.Family);
		(Toggle.FontWeight, Toggle.FontStyle) = (Sample.FontWeight, Sample.FontStyle);
	}

	void UpdateSample()
	{
		if (showing || Typed() is not { } font) return;
		// A large font is shown at a size the pad has room for.
		Sample.FontSize = Math.Clamp(font.Pixels, 4, MaximumSampleSize);
		Sample.FontWeight = font.Styles.HasFlag(FontValueStyles.Bold) ? FontWeights.Bold : FontWeights.Normal;
		Sample.FontStyle = font.Styles.HasFlag(FontValueStyles.Italic) ? FontStyles.Italic : FontStyles.Normal;
		if (FontSamples.CanWrite(Sample.Text, font.Family, Sample.FontWeight, Sample.FontStyle)) Sample.FontFamily = new FontFamily(font.Family);
		else Sample.ClearValue(TextBlock.FontFamilyProperty);
		var lines = new TextDecorationCollection();
		if (font.Styles.HasFlag(FontValueStyles.Underline)) lines.Add(TextDecorations.Underline);
		if (font.Styles.HasFlag(FontValueStyles.Strikeout)) lines.Add(TextDecorations.Strikethrough);
		Sample.TextDecorations = lines;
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
			UpdateSample();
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
