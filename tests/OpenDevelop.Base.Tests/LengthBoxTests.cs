using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a length may be, and the box for it. The box in a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class LengthBoxTests
{
	static readonly LengthRules width = new() { Minimum = 0, Maximum = double.MaxValue };
	static readonly LengthRules fontSize = new() { Minimum = 0, AboveMinimum = true, Maximum = 35791.394, Auto = false };

	[Theory]
	[InlineData("", null)]
	[InlineData("12.5", null)]
	[InlineData("0", null)]
	[InlineData("10cm", null)]
	[InlineData("10 px", null)]
	[InlineData("auto", null)]
	[InlineData("{Binding Size}", null)]
	[InlineData("10c", "Type a number, a number with a unit such as 10cm, or Auto.")]
	[InlineData("Au", "Type a number, a number with a unit such as 10cm, or Auto.")]
	[InlineData("Infinity", "Type a number, a number with a unit such as 10cm, or Auto.")]
	[InlineData("-7", "The smallest value is 0.")]
	[InlineData("-1cm", "The smallest value is 0.")]
	public void A_width_says_why_it_refuses_a_text(string text, string reason) => Assert.Equal(reason, width.WhyNot(text));

	[Theory]
	[InlineData("Auto", "Type a number, or a number with a unit such as 10cm.")]
	[InlineData("0", "The value must be greater than 0.")]
	[InlineData("-1", "The value must be greater than 0.")]
	[InlineData("40000", "The largest value is 35791.39.")]
	[InlineData("12pt", null)]
	public void A_font_size_says_why_it_refuses_a_text(string text, string reason) => Assert.Equal(reason, fontSize.WhyNot(text));

	[Theory]
	[InlineData("5", 1, "6")]
	[InlineData("0.3", 1, "1.3")]
	[InlineData("0.5", -1, "0")]
	[InlineData("0", -1, null)]
	[InlineData("Auto", 1, null)]
	[InlineData("2*", 1, null)]
	[InlineData("10cm", 1, null)]
	[InlineData("", 1, null)]
	public void A_step_stays_within_the_limits(string text, int by, string next) => Assert.Equal(next, width.Step(text, by));

	[Fact]
	public void A_step_does_not_reach_a_minimum_that_is_refused()
	{
		Assert.Null(fontSize.Step("1", -1));
		Assert.Equal("1", fontSize.Step("2", -1));
		Assert.Equal("-1", new LengthRules().Step("0", -1));
		Assert.Equal("35791.394", fontSize.Step("35791", 1));
	}

	[Theory]
	[InlineData(nameof(LengthBoxChildTests.The_arrows_come_and_go_with_the_number))]
	[InlineData(nameof(LengthBoxChildTests.A_wrong_text_is_marked_and_not_written))]
	[InlineData(nameof(LengthBoxChildTests.Rows_of_one_or_several_elements_write_their_text))]
	[InlineData(nameof(LengthBoxChildTests.The_rows_and_the_size_of_a_font_have_the_same_check))]
	public void Box(string method) => WpfTestChild.Run("-method", "*LengthBoxChildTests." + method);
}

public sealed class LengthBoxChildTests
{
	sealed class NoWindow : PresentationSource
	{
		public override Visual RootVisual { get; set; } = null!;
		public override bool IsDisposed => false;
		protected override CompositionTarget GetCompositionTargetCore() => null!;
	}

	sealed class Element
	{
		[Editor(typeof(LengthEditor), typeof(ITypeEditor)), LengthText(Minimum = 0, Auto = false), DefaultValue("0")] public string MinWidth { get; set; } = "5";
		[Editor(typeof(LengthEditor), typeof(ITypeEditor)), LengthText, ReadOnly(true)] public string Fixed { get; set; } = "7";
		[TextPart(TextPart.Family)] public string FontFamily { get; set; } = "Arial";
		[TextPart(TextPart.Size), LengthText(Minimum = 0, AboveMinimum = true, Auto = false)] public string FontSize { get; set; } = "12";
	}

	static void OnlyInChild()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by LengthBoxTests in a fresh process.");
	}

	static void Press(UIElement box, Key key)
	{
		var args = new KeyEventArgs(Keyboard.PrimaryDevice, new NoWindow(), 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };
		box.RaiseEvent(args);
		if (args.Handled) return;
		args.RoutedEvent = UIElement.KeyDownEvent;
		box.RaiseEvent(args);
	}

	static void Focus(UIElement box, bool focused)
		=> box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, focused ? null : box, focused ? box : null) {
			RoutedEvent = focused ? Keyboard.GotKeyboardFocusEvent : Keyboard.LostKeyboardFocusEvent
		});

	static void Point(UIElement box, bool over)
		=> box.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = over ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });

	// A row without a window has no editor yet.
	static LengthBox Editor(PropertyItem row) => Assert.IsType<LengthBox>(new LengthEditor().ResolveEditor(row));

	static PropertyItem Row(object selected, string property) => new PropertyGrid { SelectedObject = selected }.Properties.OfType<PropertyItem>().Single(row => row.PropertyName == property);

	[UIFact]
	public void The_arrows_come_and_go_with_the_number()
	{
		OnlyInChild();
		var length = new LengthBox("Width", new LengthRules { Minimum = 0 }) { Value = "1" };
		bool Shown() => length.Arrows.Visibility == Visibility.Visible;
		Assert.False(Shown());
		Point(length, over: true);
		Assert.True(Shown());
		Point(length, over: false);
		Assert.False(Shown());

		Focus(length.Box, focused: true);
		var room = length.Box.Padding;
		foreach (var (text, number) in new[] { ("12", true), ("12c", false), ("12cm", false), ("", false), ("A", false), ("Auto", false), ("*", false), ("2*", false), ("2", true), ("-", false), ("-7", true) }) {
			length.Box.Text = text;
			Assert.True(number == Shown(), text);
			Assert.Equal(room, length.Box.Padding);
		}

		var written = new List<string>();
		length.CommitWhenDone(() => written.Add(length.Box.Text));
		length.Box.Text = "1";
		Press(length.Box, Key.Up);
		Press(length.Box, Key.Down);
		Press(length.Box, Key.Down);
		Assert.False(length.Down.IsEnabled);
		Press(length.Box, Key.Down);
		length.Up.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		length.Box.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
		Assert.Equal(new[] { "2", "1", "0", "1", "2" }, written);
		// Without the focus the wheel scrolls the pad.
		Focus(length.Box, focused: false);
		length.Box.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
		Assert.Equal("2", length.Box.Text);
	}

	[UIFact]
	public void A_wrong_text_is_marked_and_not_written()
	{
		OnlyInChild();
		var length = new LengthBox("Width", new LengthRules { Minimum = 0 }) { Value = "5" };
		length.Box.ToolTip = "Width";
		var written = new List<string>();
		var refused = new List<string>();
		length.CommitWhenDone(() => written.Add(length.Box.Text));
		length.AddHandler(LengthBox.RefusedEvent, new RoutedEventHandler((_, e) => refused.Add(((ValueRefusedEventArgs)e).Reason)));
		Focus(length.Box, focused: true);
		length.Box.Text = "10c";
		// It can become 10cm.
		Assert.Equal((null, true, "Width"), (length.Mark.Reason, length.Mark.IsWaiting, length.Box.ToolTip));
		length.Box.Text = "10cm";
		Assert.False(length.Mark.IsWaiting);
		length.Box.Text = "-7";
		Press(length.Box, Key.Enter);
		Assert.Equal(("-7", Visibility.Visible, "The smallest value is 0."), (length.Box.Text, length.Mark.Visibility, length.Box.ToolTip));
		Assert.Equal(new[] { "The smallest value is 0." }, refused);
		Assert.Empty(written);
		// It goes at once with the first text that is right.
		length.Box.Text = "7";
		Assert.Equal((null, Visibility.Collapsed, "Width"), (length.Mark.Reason, length.Mark.Visibility, length.Box.ToolTip));
		length.Box.Text = "x";
		Press(length.Box, Key.Enter);
		Press(length.Box, Key.Escape);
		Assert.Equal(("5", null), (length.Box.Text, length.Mark.Reason));
		Press(length.Box, Key.Enter);
		Assert.Equal(new[] { "5" }, written);
	}

	[UIFact]
	public void Rows_of_one_or_several_elements_write_their_text()
	{
		OnlyInChild();
		var element = new Element();
		var row = Row(element, nameof(Element.MinWidth));
		var length = Editor(row);
		Focus(length.Box, focused: true);
		Press(length.Box, Key.Up);
		Assert.Equal(("6", "6"), (element.MinWidth, length.Box.Text));
		length.Box.Text = " 10cm ";
		Press(length.Box, Key.Enter);
		Assert.Equal(("10cm", "10cm"), (element.MinWidth, length.Box.Text));
		length.Box.Text = "Auto";
		Press(length.Box, Key.Enter);
		Assert.Equal("10cm", element.MinWidth);
		length.Box.Text = "";
		Press(length.Box, Key.Enter);
		Assert.Equal("0", element.MinWidth);

		length = Editor(Row(element, nameof(Element.Fixed)));
		Focus(length.Box, focused: true);
		Press(length.Box, Key.Up);
		Assert.Equal((true, "7", Visibility.Collapsed), (length.Box.IsReadOnly, element.Fixed, length.Arrows.Visibility));

		var (first, second) = (new Element(), new Element { MinWidth = "9" });
		length = Editor(Row(new DesignerMultiPropertyAdapter(new object[] { first, second }), nameof(Element.MinWidth)));
		Focus(length.Box, focused: true);
		Press(length.Box, Key.Up);
		Press(length.Box, Key.Enter);
		Assert.Equal(("", Visibility.Collapsed, null), (length.Box.Text, length.Arrows.Visibility, length.Mark.Reason));
		Assert.Equal(("5", "9"), (first.MinWidth, second.MinWidth));
		length.Box.Text = "3";
		Press(length.Box, Key.Enter);
		Assert.Equal(("3", "3"), (first.MinWidth, second.MinWidth));
	}

	[UIFact]
	public void The_rows_and_the_size_of_a_font_have_the_same_check()
	{
		OnlyInChild();
		var edits = new List<string>();
		var rows = new GridTracksEditor("RowDefinitions", "row", new[] { "40", "2*", "Auto" }, Array.Empty<double>(), items => edits.Add(string.Join(", ", items.Select(item => item.Text))));
		Focus(rows.Lines[0].Number, focused: true);
		Press(rows.Lines[0].Number, Key.Up);
		Assert.Equal(new[] { "41, 2*, Auto" }, edits);
		rows.Lines[1].Number.Text = "1cm";
		Press(rows.Lines[1].Number, Key.Enter);
		Assert.Equal(("1cm", "Type a number."), (rows.Lines[1].Number.Text, rows.Lines[1].Length.Mark.Reason));
		rows.Text.Text = "40, 2x";
		Press(rows.Text, Key.Enter);
		Assert.Equal("40, 2x", rows.Text.Text);
		Assert.NotNull(rows.TextMark.Reason);
		Press(rows.Text, Key.Escape);
		Assert.Equal(("40, 2*, Auto", null), (rows.Text.Text, rows.TextMark.Reason));
		Assert.Single(edits);

		var element = new Element();
		var font = TextCategoryEditor.TryCreate(new PropertyGrid { SelectedObject = element }.Properties.OfType<PropertyItem>().ToArray())!;
		Press(font.SizeBox, Key.Up);
		Assert.Equal(("13", "13 px"), (element.FontSize, font.SizeBox.Text));
		font.SizeBox.Text = "-3";
		Press(font.SizeBox, Key.Enter);
		Assert.Equal(("13", "-3", "The value must be greater than 0."), (element.FontSize, font.SizeBox.Text, font.SizeMark!.Reason));
		Press(font.SizeBox, Key.Escape);
		Assert.Equal(("13 px", null), (font.SizeBox.Text, font.SizeMark.Reason));
	}
}
