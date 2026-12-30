// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>The height of a Grid row or the width of a column: "40" (<c>px</c>), "2*" (<c>*</c>) or "Auto". One in another unit ("1cm") keeps its text.</summary>
public sealed record GridTrackLength(double Value, string Unit)
{
	public const string Pixels = "px", Star = "*", Auto = "Auto";

	public static IReadOnlyList<string> Units { get; } = new[] { Pixels, Star, Auto };

	/// <summary>The text of a length in centimeters, inches or points, whose <see cref="Value"/> is in pixels.</summary>
	public string? Written { get; init; }

	/// <summary>A length of what was typed; null without a number that is not negative (which Auto does not need).</summary>
	public static GridTrackLength? Create(string? number, string? unit)
		=> unit == Auto ? new GridTrackLength(1, Auto)
			: unit == Pixels && LayoutLength.HasPhysicalUnit(number) ? new GridTrackLength(LayoutLength.Parse(number)!.Value, Pixels) { Written = number!.Trim() }
			: unit is Pixels or Star && double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0
				? new GridTrackLength(value, unit) : null;

	public static GridTrackLength? Parse(string? text)
	{
		text = text?.Trim() ?? "";
		if (text.Equals(Auto, StringComparison.OrdinalIgnoreCase)) return Create(null, Auto);
		if (text.EndsWith('*')) return Create(text.Length == 1 ? "1" : text.Substring(0, text.Length - 1), Star);
		return Create(text.EndsWith(Pixels, StringComparison.OrdinalIgnoreCase) ? text.Substring(0, text.Length - Pixels.Length) : text, Pixels);
	}

	/// <summary>Reads "40, 2*, Auto"; null when one part is no length. An empty text has no tracks.</summary>
	public static IReadOnlyList<GridTrackLength>? ParseList(string? text)
	{
		var lengths = (text ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Parse).ToArray();
		return lengths.Contains(null) ? null : lengths!;
	}

	public string ValueText => Unit == Auto ? "" : Written ?? Value.ToString(CultureInfo.InvariantCulture);

	/// <summary>The XAML text.</summary>
	public override string ToString() => Unit switch { Auto => Auto, Star => Value == 1 ? Star : ValueText + Star, _ => ValueText };
}

/// <summary>
/// A Properties-pad row for the RowDefinitions or ColumnDefinitions of a Grid: the lengths as one text, "40, *, Auto", and a button
/// that unfolds, inside the row, a line per track with its number, its unit (after UnoPropertyGrid's GridLength editor), the size it
/// has now, and buttons that insert a track after it and delete it. A unit, an insertion and a deletion are committed at once, a
/// typed number or text on Enter and when the focus leaves. Every commit names the track each length belongs to, so that the host
/// keeps a track's other settings and moves the children along. A commit replaces the row, so which rows are unfolded is remembered.
/// </summary>
public sealed class GridTracksEditor : DockPanel
{
	static readonly HashSet<string> unfolded = new(StringComparer.Ordinal);

	readonly IReadOnlyList<string> committed;
	readonly IReadOnlyList<double> sizes;
	readonly Action<IReadOnlyList<DesignerCollectionItemEdit>> commit;
	readonly List<Line> lines = new();
	readonly StackPanel panel = new() { Margin = new Thickness(0, 2, 0, 4) };
	readonly string track, propertyName;
	string sent;

	/// <param name="track">"row" or "column", for the tooltips.</param>
	/// <param name="committed">The text of each length.</param>
	/// <param name="sizes">The measured sizes; may be empty.</param>
	/// <param name="commit">Writes the new list; an entry's SourceIndex is the track it was, or -1 for a new one.</param>
	public GridTracksEditor(string propertyName, string track, IReadOnlyList<string> committed, IReadOnlyList<double> sizes, Action<IReadOnlyList<DesignerCollectionItemEdit>> commit)
	{
		(this.track, this.propertyName, this.committed, this.sizes, this.commit) = (track, propertyName, committed, sizes, commit);
		sent = Signature(committed.Select((text, index) => Edit(index, text)));
		LastChildFill = true;
		Toggle = new ToggleButton {
			Content = track == "row" ? "☰" : "|||", MinWidth = 22, Padding = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Top,
			ToolTip = OfTrack(DesignerText.Get("Designer.Grid.EditRows", "Edit each row"), DesignerText.Get("Designer.Grid.EditColumns", "Edit each column")), IsChecked = unfolded.Contains(propertyName)
		};
		Text = new TextBox { ToolTip = string.Join(", ", committed) + "\n" + OfTrack(DesignerText.Get("Designer.Grid.RowSizes", "The size of each row: 40 (pixels), * or 2* (a share of the rest) or Auto"),
			DesignerText.Get("Designer.Grid.ColumnSizes", "The size of each column: 40 (pixels), * or 2* (a share of the rest) or Auto")), VerticalAlignment = VerticalAlignment.Top };
		AutomationProperties.SetName(Text, propertyName);
		TextMark = new WrongValueMark(Text, () => Text.Text == string.Join(", ", committed) || GridTrackLength.ParseList(Text.Text) != null ? null
			: DesignerText.Get("Designer.Length.List", "Type lengths such as 40, 2*, 10cm or Auto, with commas between them.")) { VerticalAlignment = VerticalAlignment.Stretch };
		Text.TextChanged += (_, _) => TextMark.Typed();
		Text.KeyDown += (_, e) => OnKey(e, () => CommitText(leaving: false));
		Text.LostKeyboardFocus += (_, _) => CommitText(leaving: true);
		Add = Button("+", OfTrack(DesignerText.Get("Designer.Grid.AddRow", "Add a row"), DesignerText.Get("Designer.Grid.AddColumn", "Add a column")), () => Insert(lines.Count));
		Add.HorizontalAlignment = HorizontalAlignment.Left;
		panel.KeyDown += (_, e) => OnKey(e, () => Commit(leaving: false));
		panel.AddHandler(LengthBox.SteppedEvent, new RoutedEventHandler((_, _) => Commit(leaving: false)));
		panel.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false && !lines.Any(line => line.Unit.IsDropDownOpen)) Commit(); };
		Toggle.Click += (_, _) => {
			if (Toggle.IsChecked == true) unfolded.Add(propertyName); else unfolded.Remove(propertyName);
			Revert();
		};
		SetDock(panel, Dock.Bottom);
		SetDock(Toggle, Dock.Right);
		Children.Add(panel);
		Children.Add(Toggle);
		Children.Add(new Grid { VerticalAlignment = VerticalAlignment.Top, Children = { Text, WholeText.Over(Text), TextMark } });
		WholeRow.Use(this, panel);
		Revert();
	}

	string OfTrack(string row, string column) => track == "row" ? row : column;

	public ToggleButton Toggle { get; }
	/// <summary>All lengths, "40, *, Auto".</summary>
	public TextBox Text { get; }
	public WrongValueMark TextMark { get; }
	/// <summary>Adds a track at the end.</summary>
	public Button Add { get; }
	public IReadOnlyList<Line> Lines => lines;

	/// <summary>The controls of one track.</summary>
	public sealed record Line(int SourceIndex, LengthBox Length, ComboBox Unit, TextBlock Size, Button Insert, Button Delete, FrameworkElement Row)
	{
		public TextBox Number => Length.Box;
	}

	void Revert()
	{
		Text.Text = string.Join(", ", committed);
		lines.Clear();
		for (var i = 0; i < committed.Count; i++) lines.Add(CreateLine(i, i, GridTrackLength.Parse(committed[i])));
		TextMark.Check();
		ShowLines();
	}

	void ShowLines()
	{
		panel.Visibility = Toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
		panel.Children.Clear();
		foreach (var line in lines) panel.Children.Add(line.Row);
		panel.Children.Add(Add);
	}

	static LengthRules RulesOf(object? unit) => new() { Minimum = 0, Maximum = double.MaxValue, Auto = false, Units = unit is not GridTrackLength.Star, Expressions = false };

	Line CreateLine(int index, int source, GridTrackLength? length)
	{
		var measured = source >= 0 && source < sizes.Count ? sizes[source] : double.NaN;
		var number = new LengthBox($"{propertyName} {index + 1}", RulesOf(length?.Unit)) { Value = length?.ValueText ?? "", MinWidth = 40, IsEnabled = length?.Unit != GridTrackLength.Auto, VerticalAlignment = VerticalAlignment.Center };
		number.Box.ToolTip = DesignerText.Get("Designer.Properties.Size", "Size");
		var unit = new ComboBox { ItemsSource = GridTrackLength.Units, SelectedItem = length?.Unit, ToolTip = DesignerText.Get("Designer.Grid.Unit", "Pixels, a share of the rest (*) or as large as the content (Auto)"), MinWidth = 48, Margin = new Thickness(2, 0, 2, 0) };
		var size = new TextBlock { Text = double.IsNaN(measured) ? "" : measured.ToString("0.#", CultureInfo.InvariantCulture), ToolTip = DesignerText.Get("Designer.Grid.SizeNow", "Size now"), MinWidth = 24, Opacity = 0.6,
			TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
		var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
		Line line = null!;
		var insert = Button("+", OfTrack(DesignerText.Get("Designer.Grid.InsertRow", "Insert a row after this one"), DesignerText.Get("Designer.Grid.InsertColumn", "Insert a column after this one")), () => Insert(lines.IndexOf(line) + 1));
		var delete = Button("×", OfTrack(DesignerText.Get("Designer.Grid.DeleteRow", "Delete this row"), DesignerText.Get("Designer.Grid.DeleteColumn", "Delete this column")), () => { lines.Remove(line); ShowLines(); Commit(); });
		foreach (var control in new FrameworkElement[] { delete, insert, size, unit }) {
			SetDock(control, Dock.Right);
			row.Children.Add(control);
		}
		row.Children.Add(number);
		// Beside a narrow name column there is room only for what says something.
		void ShowNeeded()
		{
			number.Visibility = unit.SelectedItem is GridTrackLength.Auto ? Visibility.Collapsed : Visibility.Visible;
			size.Visibility = unit.SelectedItem is GridTrackLength.Pixels ? Visibility.Collapsed : Visibility.Visible;
		}
		ShowNeeded();
		unit.SelectionChanged += (_, _) => {
			// A number means something else in the other unit: pixels start at the size the track has now, a share at 1.
			number.IsEnabled = unit.SelectedItem is not GridTrackLength.Auto;
			number.Rules = RulesOf(unit.SelectedItem);
			number.Value = unit.SelectedItem switch {
				GridTrackLength.Star => "1",
				GridTrackLength.Pixels => double.IsNaN(measured) ? "40" : Math.Max(1, Math.Round(measured)).ToString(CultureInfo.InvariantCulture),
				_ => ""
			};
			number.Revert();
			ShowNeeded();
			if (!unit.IsDropDownOpen && !unit.IsKeyboardFocusWithin) Commit();
		};
		unit.DropDownClosed += (_, _) => Commit();
		return line = new Line(source, number, unit, size, insert, delete, row);
	}

	Button Button(string text, string toolTip, Action click)
	{
		var button = new Button { Content = text, ToolTip = toolTip, MinWidth = 18, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(1, 0, 0, 0) };
		button.Click += (_, _) => click();
		return button;
	}

	void Insert(int index)
	{
		lines.Insert(index, CreateLine(index, -1, GridTrackLength.Create("1", GridTrackLength.Star)));
		ShowLines();
		Commit();
	}

	/// <summary>Writes the lines; when one holds no length, shows the committed ones again.</summary>
	public void Commit() => Commit(leaving: true);

	// After Enter a wrong number stays to be corrected.
	void Commit(bool leaving)
	{
		if (lines.Any(line => line.Length.Refuses())) {
			if (leaving) Revert();
			return;
		}
		var edits = new List<DesignerCollectionItemEdit>();
		foreach (var line in lines) {
			if (GridTrackLength.Create(line.Number.Text, line.Unit.SelectedItem as string) is not { } length) {
				Revert();
				return;
			}
			edits.Add(Edit(line.SourceIndex, length.ToString()));
		}
		Send(edits);
	}

	/// <summary>Writes the text. Its lengths belong to the tracks in their order: more are added at the end, fewer remove the last.</summary>
	public void CommitText() => CommitText(leaving: true);

	void CommitText(bool leaving)
	{
		if (TextMark.Check() is { } reason) {
			RaiseEvent(new ValueRefusedEventArgs(propertyName, Text.Text, reason));
			if (leaving) Revert();
			return;
		}
		if (Text.Text == string.Join(", ", committed)) return;
		if (GridTrackLength.ParseList(Text.Text) is { } lengths)
			Send(lengths.Select((length, index) => Edit(index < committed.Count ? index : -1, length.ToString())).ToArray());
		else
			Revert();
	}

	void Send(IReadOnlyList<DesignerCollectionItemEdit> edits)
	{
		// The focus leaves the row when the committed value replaces it, which must not write the same again.
		var key = Signature(edits);
		if (key == sent) return;
		sent = key;
		commit(edits);
	}

	static DesignerCollectionItemEdit Edit(int source, string text) => new() { SourceIndex = source, Text = text };
	static string Signature(IEnumerable<DesignerCollectionItemEdit> edits) => string.Join(",", edits.Select(edit => edit.SourceIndex + ":" + edit.Text));

	void OnKey(KeyEventArgs e, Action enter)
	{
		if (e.Key == Key.Enter) enter();
		else if (e.Key == Key.Escape) Revert();
		else return;
		e.Handled = true;
	}
}
