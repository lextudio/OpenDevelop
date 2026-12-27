using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FormsColorsTests
{
	[Theory]
	[InlineData("Control", BrushEditModel.ResourceKind, "Control", "Control")]
	[InlineData("Red", BrushEditModel.ResourceKind, "Red", "Red")]
	[InlineData("1, 2, 3", BrushEditModel.SolidKind, "#FF010203", "1, 2, 3")]
	[InlineData("128, 1, 2, 3", BrushEditModel.SolidKind, "#80010203", "128, 1, 2, 3")]
	public void AColor_IsABrushAndBackAgain(string value, string kind, string content, string text)
	{
		var brush = FormsColors.ToBrush(value);
		Assert.Equal((kind, content), (brush.Kind, kind == BrushEditModel.SolidKind ? brush.Color : brush.ResourceKey));
		Assert.Equal(text, FormsColors.ToText(brush));
	}

	[Theory]
	[InlineData("")]
	[InlineData(null)]
	[InlineData("no color")]
	public void WhatIsNoColor_IsNoBrush(string? value) => Assert.Equal(BrushEditModel.NullKind, FormsColors.ToBrush(value).Kind);

	[Fact]
	public void NamedColors_AreTheOnlyResources_AndGiveTheirColor()
	{
		var model = new BrushEditModel(FormsColors.ToBrush("Red"), FormsColors.Names, namedColors: FormsColors.Named);
		Assert.Equal(FormsColors.Names, model.ResourceEntries);
		Assert.Equal("#FFFF0000", BrushEditModel.FormatColor(model.SelectedColor));
		Assert.NotNull(model.ToPreviewBrush());

		Assert.True(model.SelectResourceEntry("Blue"));
		// A color of the user's own begins with the named one.
		model.SetKind(BrushEditModel.SolidKind);
		Assert.Equal(("0, 0, 255", true), (FormsColors.ToText(model.ToInfo()), model.IsChanged));
		Assert.Throws<ArgumentException>(() => FormsColors.ToText(new DesignerBrushInfo { Kind = BrushEditModel.LinearKind }));
	}

	/// <summary>The host names a color that has a name, also one of the user's own, which is the same color for the editor.</summary>
	[Fact]
	public void AColorOfTheUsersOwn_IsTheNamedOneThatTheHostMakesOfIt()
	{
		BrushEditModel Model(string value) => new(FormsColors.ToBrush(value), FormsColors.Names, namedColors: FormsColors.Named);
		var own = Model("Red");
		own.SelectedColor = System.Windows.Media.Colors.Blue;
		Assert.Contains(own.Text, Model("Blue").Texts);
		Assert.DoesNotContain(own.Text, Model("Red").Texts);
		// Another name for the same color is another value.
		Assert.DoesNotContain(Model("Control").Text, Model("ButtonFace").Texts);
	}

	[Fact]
	public void SolidColorPage_WritesNothingBeforeAColorIsChosen()
		=> WpfTestChild.Run("-method", "*FormsColorsChildTests.SolidColorPage_WritesNothingBeforeAColorIsChosen");
}

public sealed class FormsColorsChildTests
{
	[UIFact]
	public void SolidColorPage_WritesNothingBeforeAColorIsChosen()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by FormsColorsTests in a fresh process.");
		foreach (var value in new[] { "Control", "" }) {
			var model = new BrushEditModel(FormsColors.ToBrush(value), FormsColors.Names, namedColors: FormsColors.Named);
			var before = model.Text;
			var written = 0;
			var panel = new BrushEditorPanel(model, BrushKinds.Solid | BrushKinds.Resource);
			panel.Edited += (_, _) => written++;
			var tabs = panel.Children.OfType<UniformGrid>().First().Children.OfType<ToggleButton>().ToArray();
			var hex = Boxes(panel).Single(box => box.Text.StartsWith('#'));

			tabs[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			Assert.Equal((true, false), (tabs[0].IsChecked, tabs[1].IsChecked));
			Assert.True(IsShown(hex, panel));
			// To leave a box is no choice.
			hex.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
			Assert.Equal((before, 0), (model.Text, written));

			tabs[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			Assert.False(IsShown(hex, panel));
			tabs[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			hex.Text = "#FF010203";
			hex.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
			Assert.Equal(("1, 2, 3", 1, true), (FormsColors.ToText(model.ToInfo()), written, IsShown(hex, panel)));
		}

		// A brush of WPF is another one with its kind.
		var brush = new BrushEditModel(new DesignerBrushInfo { Kind = BrushEditModel.NullKind });
		var editor = new BrushEditorPanel(brush);
		editor.Children.OfType<UniformGrid>().First().Children.OfType<ToggleButton>().ElementAt(1).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		Assert.Equal((BrushEditModel.SolidKind, true), (brush.Kind, brush.IsChanged));
	}

	static IEnumerable<TextBox> Boxes(DependencyObject element)
		=> LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().SelectMany(child => child is TextBox box ? [box] : Boxes(child));

	static bool IsShown(FrameworkElement element, DependencyObject root)
	{
		for (DependencyObject? parent = element; parent != null && parent != root; parent = LogicalTreeHelper.GetParent(parent))
			if (parent is UIElement { Visibility: not Visibility.Visible }) return false;
		return true;
	}
}
