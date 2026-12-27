using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Lengths typed into the Properties pad. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class LengthTextTests
{
	[Fact]
	public void A_length_keeps_what_was_typed()
		=> WpfTestChild.Run("-method", "*LengthTextChildTests.A_length_keeps_what_was_typed");
}

public sealed class LengthTextChildTests
{
	sealed class Typed
	{
		[LayoutPart(LayoutPart.Width), LengthText] public string Width { get; set; } = "5";
		[LayoutPart(LayoutPart.Height), LengthText] public string Height { get; set; } = "Auto";
		[TextPart(TextPart.Family)] public string FontFamily { get; set; } = "Arial";
		[TextPart(TextPart.Size), LengthText] public string FontSize { get; set; } = "12";
	}

	/// <summary>Another designer, which takes numbers only.</summary>
	sealed class Numbers
	{
		[LayoutPart(LayoutPart.Width)] public string Width { get; set; } = "5";
		[LayoutPart(LayoutPart.Height), DefaultValue("")] public string Height { get; set; } = "7";
	}

	sealed class NoWindow : PresentationSource
	{
		public override Visual RootVisual { get; set; } = null!;
		public override bool IsDisposed => false;
		protected override CompositionTarget GetCompositionTargetCore() => null!;
	}

	static PropertyItem[] Rows(object selected) => new PropertyGrid { SelectedObject = selected }.Properties.OfType<PropertyItem>().ToArray();

	static void Type(TextBox box, string text)
	{
		box.Text = text;
		Enter(box);
	}

	static void Enter(UIElement box)
		=> box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new NoWindow(), 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });

	[UIFact]
	public void A_length_keeps_what_was_typed()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by LengthTextTests in a fresh process.");
		var typed = new Typed();
		var layout = LayoutCategoryEditor.TryCreate(Rows(typed))!;
		var width = layout.Boxes(LayoutPart.Width)[0];
		var height = layout.Boxes(LayoutPart.Height)[0];
		Assert.Equal(("5", ""), (width.Text, height.Text));
		Type(width, " 10cm ");
		Assert.Equal(("10cm", "10cm"), (typed.Width, width.Text));
		Type(width, "Auto");
		Assert.Equal(("Auto", ""), (typed.Width, width.Text));
		Type(height, "2in");
		Assert.Equal("2in", typed.Height);
		// As long as before, but written in another way.
		Type(height, "192");
		Assert.Equal(("192", "192"), (typed.Height, height.Text));

		var size = TextCategoryEditor.TryCreate(Rows(typed))!.SizeBox;
		Assert.Equal("12 px", size.Text);
		size.Text = "12pt";
		Enter(size);
		Assert.Equal(("12pt", "12pt"), (typed.FontSize, size.Text));
		size.Text = "16";
		Enter(size);
		Assert.Equal(("16", "16 px"), (typed.FontSize, size.Text));
		size.Text = "18 px";
		Enter(size);
		Assert.Equal(("18", "18 px"), (typed.FontSize, size.Text));

		var numbers = new Numbers();
		layout = LayoutCategoryEditor.TryCreate(Rows(numbers))!;
		Type(layout.Boxes(LayoutPart.Width)[0], "1in");
		Assert.Equal("96", numbers.Width);
		Type(layout.Boxes(LayoutPart.Height)[0], "Auto");
		Assert.Equal("", numbers.Height);
	}
}
