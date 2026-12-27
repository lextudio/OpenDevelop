using System.Windows;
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
}
