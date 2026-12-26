using System;
using System.Linq;
using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class TextCategoryEditorTests
{
	[Theory]
	[InlineData("12", 12.0)]
	[InlineData("12 px", 12.0)]
	[InlineData("14.5px", 14.5)]
	[InlineData("9pt", 12.0)]
	[InlineData("0", null)]
	[InlineData("-3", null)]
	[InlineData("Auto", null)]
	[InlineData("big", null)]
	[InlineData("", null)]
	public void ReadsASizeWithAnyUnitOfXaml(string typed, double? size)
	{
		var read = TextCategoryEditor.ParseSize(typed);
		Assert.Equal(size.HasValue, read.HasValue);
		if (size is { } expected) Assert.Equal(expected, read!.Value, 6);
	}

	[Fact]
	public void Only_a_font_of_several_properties_can_show_its_rows()
		=> WpfTestChild.Run("-method", "*TextCategoryEditorChildTests.Only_a_font_of_several_properties_can_show_its_rows");
}

public sealed class TextCategoryEditorChildTests
{
	sealed class OneFont
	{
		[TextPart(TextPart.Font)] public string Font { get; set; } = "Arial, 9pt";
	}

	sealed class SeveralParts
	{
		[TextPart(TextPart.Family)] public string FontFamily { get; set; } = "Arial";
		[TextPart(TextPart.Size)] public double FontSize { get; set; } = 12;
	}

	[UIFact]
	public void Only_a_font_of_several_properties_can_show_its_rows()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TextCategoryEditorTests in a fresh process.");
		static TextCategoryEditor EditorFor(object selected)
		{
			var grid = new PropertyGrid { SelectedObject = selected };
			return TextCategoryEditor.TryCreate(grid.Properties.OfType<PropertyItem>().ToArray())!;
		}
		var parts = EditorFor(new SeveralParts());
		Assert.NotNull(parts.RowsButton.Parent);
		parts.RowsButton.IsChecked = true;
		parts.RowsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		Assert.True(EditorFor(new SeveralParts()).RowsShown);

		// The choice made for the other kind does not bring the row of this one back.
		var font = EditorFor(new OneFont());
		Assert.Null(font.RowsButton.Parent);
		Assert.False(font.RowsShown);
	}
}
