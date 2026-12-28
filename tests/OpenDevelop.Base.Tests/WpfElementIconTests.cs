using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.WpfDesign.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The icons of WPF elements in the Toolbox and the Document Outline. In a child process, as for <see cref="WpfToolboxTests"/>.</summary>
public sealed class WpfElementIconTests
{
	[Fact]
	public void Icons() => WpfTestChild.Run("-method", "*WpfElementIconChildTests." + nameof(WpfElementIconChildTests.Viewport3D_AndAUserControlOfTheProject_HaveTheirOwnIcons));

	[Fact]
	public void AnIconInATemplate_StillFollowsTheTheme() => WpfTestChild.Run("-method", "*WpfElementIconChildTests." + nameof(WpfElementIconChildTests.AnIconInATemplate_StillFollowsTheTheme));
}

public sealed class WpfElementIconChildTests
{
	[UIFact]
	public void Viewport3D_AndAUserControlOfTheProject_HaveTheirOwnIcons()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by WpfElementIconTests in a fresh process.");
		if (Application.Current == null)
			_ = new Application();
		var scene = PresentationResourceService.GetImageSource("Icons.16x16.ThreeDScene");
		Assert.NotNull(scene);
		Assert.Same(scene, DesignerTypeIcons.GetIcon("Viewport3D"));

		var userControl = PresentationResourceService.GetImageSource("Icons.16x16.UserControl");
		Assert.NotNull(userControl);
		var pane = new SharedToolboxItem("IconTests", "IconTestsPane", "wpf", icon: userControl, payload: new object());
		SharedToolbox.Instance.AddItems([pane]);
		try
		{
			Assert.Same(userControl, WpfToolbox.GetIcon(new DesignerElementNode { Type = "IconTestsPane" }));
			Assert.Same(DesignerTypeIcons.GetIcon("Button"), WpfToolbox.GetIcon(new DesignerElementNode { Type = "Button" }));
		}
		finally
		{
			SharedToolbox.Instance.RemoveItems(item => item == pane);
		}
	}

	[UIFact]
	public void AnIconInATemplate_StillFollowsTheTheme()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by WpfElementIconTests in a fresh process.");
		if (Application.Current == null)
			_ = new Application();
		const string names = """
			xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			xmlns:core="clr-namespace:ICSharpCode.Core.Presentation;assembly=ICSharpCode.Core.Presentation"
			""";
		var template = (DataTemplate)XamlReader.Parse($"<DataTemplate {names}><Image Source=\"{{core:GetBitmap Icons.16x16.OpenFile}}\" /></DataTemplate>");
		var style = (Style)XamlReader.Parse($"<Style {names} TargetType=\"{{x:Type Image}}\"><Setter Property=\"Source\" Value=\"{{core:GetBitmap Icons.16x16.PasteReplace}}\" /></Style>");
		var icons = new[] { "Icons.16x16.OpenFile", "Icons.16x16.PasteReplace" }.Select(PresentationResourceService.GetImageSource).ToArray();

		Assert.Same(icons[0], ((Image)template.LoadContent()).Source);
		Assert.Same(icons[1], new Image { Style = style }.Source);
		// A frozen icon keeps its colors when the theme changes.
		Assert.All(icons, icon => Assert.False(icon.IsFrozen));
	}
}
