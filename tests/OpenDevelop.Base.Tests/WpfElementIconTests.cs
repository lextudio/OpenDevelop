using System.Windows;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.WpfDesign.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The icons of WPF elements in the Toolbox and the Document Outline.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class WpfElementIconTests
{
	[UIFact]
	public void Viewport3D_AndAUserControlOfTheProject_HaveTheirOwnIcons()
	{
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
