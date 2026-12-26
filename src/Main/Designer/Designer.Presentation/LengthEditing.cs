// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>What the text of a length may be, and how the arrows change it.</summary>
public sealed record LengthRules
{
	public double Minimum { get; init; } = double.NegativeInfinity;
	/// <summary>The minimum itself is refused, as 0 for a font size.</summary>
	public bool AboveMinimum { get; init; }
	/// <summary><see cref="double.MaxValue"/> takes every number, but not "Infinity".</summary>
	public double Maximum { get; init; } = double.PositiveInfinity;
	public bool Auto { get; init; } = true;
	/// <summary>Whether a number may have a unit (px, cm, in, pt).</summary>
	public bool Units { get; init; } = true;
	/// <summary>Whether a text in braces, such as a binding, is left to the designer.</summary>
	public bool Expressions { get; init; } = true;

	/// <summary>Why the property does not take a text, in the user's language; null when it takes it. An empty text is no mistake.</summary>
	public string? WhyNot(string? text)
	{
		text = (text ?? "").Trim();
		if (text.Length == 0 || Expressions && text[0] == '{') return null;
		double value;
		if (!Units) {
			if (Number(text) is not { } number) return DesignerText.Get("Designer.Length.NumberOnly", "Type a number.");
			value = number;
		} else {
			try {
				if (new LengthConverter().ConvertFromInvariantString(text) is not double length) return NoLength;
				value = length;
			} catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException or OverflowException) {
				return NoLength;
			}
		}
		if (double.IsNaN(value)) return Auto ? null : NoLength;
		if (double.IsNegativeInfinity(value)) return NoLength;
		if (value < Minimum) return string.Format(AboveMinimum ? MoreThan : DesignerText.Get("Designer.Length.AtLeast", "The smallest value is {0}."), Format(Minimum));
		if (AboveMinimum && value <= Minimum) return string.Format(MoreThan, Format(Minimum));
		if (value > Maximum) return Maximum == double.MaxValue ? NoLength : string.Format(DesignerText.Get("Designer.Length.AtMost", "The largest value is {0}."), Format(Maximum));
		return null;
	}

	string NoLength => Auto ? DesignerText.Get("Designer.Length.InvalidOrAuto", "Type a number, a number with a unit such as 10cm, or Auto.")
		: DesignerText.Get("Designer.Length.Invalid", "Type a number, or a number with a unit such as 10cm.");
	static string MoreThan => DesignerText.Get("Designer.Length.MoreThan", "The value must be greater than {0}.");
	static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

	/// <summary>The number that a text is, without a unit; null for any other text.</summary>
	public static double? Number(string? text)
		=> double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

	/// <summary>The text one step further, not beyond the limits; null where the text is no number or stands at the limit.</summary>
	public string? Step(string? text, int by)
	{
		if (Number(text) is not { } value) return null;
		// 0.3 and not 0.30000000000000004.
		var next = Math.Abs(value) < 1e15 ? (double)((decimal)value + by) : value + by;
		if (by < 0 && (next < Minimum || AboveMinimum && next <= Minimum)) next = AboveMinimum ? value : Minimum;
		if (by > 0 && next > Maximum) next = Maximum;
		return by < 0 ? next < value ? Text() : null : next > value ? Text() : null;

		string Text() => next.ToString(CultureInfo.InvariantCulture);
	}
}

/// <summary>A red frame over an editor whose text is wrong, with the reason as the tooltip of the editor. While the user types it waits a
/// moment, since "10c" is on the way to "10cm"; it goes with the first text that is right.</summary>
public sealed class WrongValueMark : Border
{
	readonly FrameworkElement editor;
	readonly Func<string?> whyNot;
	readonly DispatcherTimer timer;
	object? toolTip;

	/// <param name="whyNot">Why the text of the editor is wrong, or null.</param>
	public WrongValueMark(FrameworkElement editor, Func<string?> whyNot)
	{
		(this.editor, this.whyNot) = (editor, whyNot);
		IsHitTestVisible = false;
		BorderThickness = new Thickness(1);
		// Stands out from the light and the dark theme.
		BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x14, 0x00));
		Visibility = Visibility.Collapsed;
		timer = new DispatcherTimer(DispatcherPriority.Normal, editor.Dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
		timer.Tick += (_, _) => Check();
		Unloaded += (_, _) => timer.Stop();
	}

	/// <summary>The reason that shows; null without a mark.</summary>
	public string? Reason { get; private set; }

	/// <summary>Whether a wrong text is about to get its mark.</summary>
	public bool IsWaiting => timer.IsEnabled;

	/// <summary>To be called for each change of the text.</summary>
	public void Typed()
	{
		timer.Stop();
		if (Reason != null || whyNot() == null) Check();
		else timer.Start();
	}

	/// <summary>Looks at the text now, and says why it is wrong, or null.</summary>
	public string? Check()
	{
		timer.Stop();
		var reason = whyNot();
		if (reason == Reason) return reason;
		if (Reason == null) toolTip = editor.ToolTip;
		Reason = reason;
		editor.ToolTip = reason ?? toolTip;
		AutomationProperties.SetHelpText(editor, reason ?? "");
		Visibility = reason == null ? Visibility.Collapsed : Visibility.Visible;
		return reason;
	}
}

/// <summary>A text that an editor of the Properties pad did not take.</summary>
public sealed class ValueRefusedEventArgs(string property, string text, string reason) : RoutedEventArgs(LengthBox.RefusedEvent)
{
	public string Property { get; } = property;
	public string Text { get; } = text;
	public string Reason { get; } = reason;
}

/// <summary>
/// A box for a length: a number, a number with a unit, or a word such as "Auto". While it holds a plain number, and the user edits it or
/// points at it, it has arrows; the arrow keys and, with the focus, the wheel do the same. From the start of the editing the arrows have
/// their room, so that nothing moves while they come and go. A wrong text gets a <see cref="WrongValueMark"/>.
/// The box writes nothing by itself: its owner calls <see cref="CommitWhenDone"/>, or handles <see cref="SteppedEvent"/> and asks <see cref="Refuses"/>.
/// </summary>
public sealed class LengthBox : Grid
{
	const double ArrowsWidth = 14;

	/// <summary>The arrows have changed the text, which is to be written. It goes down to the box, so that the Properties pad knows of it before the owner writes and the row is built anew.</summary>
	public static readonly RoutedEvent SteppedEvent = EventManager.RegisterRoutedEvent("Stepped", RoutingStrategy.Tunnel, typeof(RoutedEventHandler), typeof(LengthBox));
	/// <summary>A wrong text was not taken; the arguments are <see cref="ValueRefusedEventArgs"/>.</summary>
	public static readonly RoutedEvent RefusedEvent = EventManager.RegisterRoutedEvent("Refused", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(LengthBox));

	public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(LengthBox),
		new PropertyMetadata(null, (box, e) => ((LengthBox)box).OnValueChanged(e.OldValue as string)));

	readonly string property;
	readonly WrongValueMark mark;
	LengthRules rules;
	bool hasFocus, hasPointer;

	/// <param name="property">The name of the property, for the screen reader and the message about a wrong text.</param>
	public LengthBox(string property, LengthRules rules)
	{
		(this.property, this.rules) = (property, rules);
		Box = new TextBox { VerticalAlignment = VerticalAlignment.Center };
		AutomationProperties.SetName(Box, property);
		Up = Arrow("M 0 3 L 3 0 L 6 3 Z", "Designer.Length.Increase", "Increase", 1);
		Down = Arrow("M 0 0 L 6 0 L 3 3 Z", "Designer.Length.Decrease", "Decrease", -1);
		Arrows = new UniformGrid { Columns = 1, Width = ArrowsWidth, Margin = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Right, Children = { Up, Down } };
		mark = new WrongValueMark(Box, WhyNot);
		foreach (var child in new UIElement[] { Box, Arrows, mark }) Children.Add(child);

		Box.TextChanged += (_, _) => {
			mark.Typed();
			Update();
		};
		Box.GotKeyboardFocus += (_, _) => { hasFocus = true; Update(); };
		Box.LostKeyboardFocus += (_, _) => { hasFocus = false; Update(); };
		Box.IsEnabledChanged += (_, _) => Update();
		MouseEnter += (_, _) => { hasPointer = true; Update(); };
		MouseLeave += (_, _) => { hasPointer = false; Update(); };
		// Before the box itself and what scrolls around it.
		PreviewKeyDown += (_, e) => {
			if (e.Key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.None && IsNumber) {
				Step(e.Key == Key.Up ? 1 : -1);
				e.Handled = true;
			}
		};
		PreviewMouseWheel += (_, e) => {
			if (!hasFocus || !IsNumber || e.Delta == 0) return;
			Step(e.Delta > 0 ? 1 : -1);
			e.Handled = true;
		};
		Update();
	}

	public TextBox Box { get; }
	public RepeatButton Up { get; }
	public RepeatButton Down { get; }
	public UIElement Arrows { get; }
	public WrongValueMark Mark => mark;

	/// <summary>The text that the property has; null for several elements that differ, or for none.</summary>
	public string? Value {
		get => (string?)GetValue(ValueProperty);
		set => SetValue(ValueProperty, value);
	}

	public LengthRules Rules {
		get => rules;
		set {
			rules = value;
			mark.Typed();
			Update();
		}
	}

	bool IsNumber => !Box.IsReadOnly && Box.IsEnabled && LengthRules.Number(Box.Text) != null;

	// What the property has already is not judged, whatever it is.
	string? WhyNot() => Box.Text == (Value ?? "") ? null : rules.WhyNot(Box.Text);

	void OnValueChanged(string? before)
	{
		// What the user is typing stays.
		if (!hasFocus || Box.Text == (before ?? "")) Revert();
	}

	/// <summary>Shows the text of the property again.</summary>
	public void Revert()
	{
		Box.Text = Value ?? "";
		mark.Check();
	}

	/// <summary>Shows or hides the arrows and makes room for them; to be called, too, after the look of the box was set.</summary>
	public void Update()
	{
		var number = IsNumber;
		var canEdit = !Box.IsReadOnly && Box.IsEnabled;
		Arrows.Visibility = number && (hasFocus || hasPointer) ? Visibility.Visible : Visibility.Collapsed;
		Box.Padding = new Thickness(2, 0, canEdit && (hasFocus || hasPointer && number) ? 2 + ArrowsWidth : 2, 0);
		Up.IsEnabled = number && rules.Step(Box.Text, 1) != null;
		Down.IsEnabled = number && rules.Step(Box.Text, -1) != null;
	}

	void Step(int by)
	{
		if (!IsNumber || rules.Step(Box.Text, by) is not { } next) return;
		if (!hasFocus) Box.Focus();
		Box.Text = next;
		Box.CaretIndex = next.Length;
		RaiseEvent(new RoutedEventArgs(SteppedEvent));
	}

	/// <summary>Whether the text is wrong; then it gets its mark, and the Properties pad says why.</summary>
	public bool Refuses()
	{
		if (mark.Check() is not { } reason) return false;
		RaiseEvent(new ValueRefusedEventArgs(property, Box.Text, reason));
		return true;
	}

	/// <summary>Writes the text on Enter, for each step of the arrows, and when the focus leaves. A wrong text stays after Enter to be corrected; when the
	/// focus leaves, the text of the property comes back, as with Escape.</summary>
	public void CommitWhenDone(Action commit)
	{
		AddHandler(SteppedEvent, new RoutedEventHandler((_, _) => commit()));
		KeyDown += (_, e) => {
			if (e.Key == Key.Enter) {
				if (!Refuses()) commit();
			} else if (e.Key == Key.Escape && Box.Text != (Value ?? "")) {
				Revert();
				Box.SelectAll();
			} else {
				return;
			}
			e.Handled = true;
		};
		Box.LostKeyboardFocus += (_, _) => {
			// A box that is taken away with its row loses the focus as well.
			if (PresentationSource.FromVisual(this) == null) return;
			if (Refuses()) Revert();
			else commit();
		};
	}

	RepeatButton Arrow(string data, string resource, string english, int by)
	{
		var shape = new Path { Data = Geometry.Parse(data), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		shape.SetResourceReference(Shape.FillProperty, "Foreground");
		var area = new FrameworkElementFactory(typeof(Border));
		area.SetValue(Border.BackgroundProperty, Brushes.Transparent);
		area.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
		var template = new ControlTemplate(typeof(RepeatButton)) { VisualTree = area };
		template.Triggers.Add(new Trigger { Property = IsMouseOverProperty, Value = true, Setters = { new Setter(OpacityProperty, 1.0) } });
		template.Triggers.Add(new Trigger { Property = IsEnabledProperty, Value = false, Setters = { new Setter(OpacityProperty, 0.25) } });
		var style = new Style(typeof(RepeatButton));
		style.Setters.Add(new Setter(OpacityProperty, 0.7));
		style.Setters.Add(new Setter(Control.TemplateProperty, template));
		var button = new RepeatButton { Content = shape, Style = style, Focusable = false, Cursor = Cursors.Arrow };
		AutomationProperties.SetName(button, DesignerText.Get(resource, english));
		button.Click += (_, _) => Step(by);
		return button;
	}
}
