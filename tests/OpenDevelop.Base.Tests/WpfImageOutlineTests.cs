using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Which elements of a WPF page the designer draws a thin outline around, because they show nothing themselves.</summary>
public sealed class WpfImageOutlineTests
{
	static DesignerElementNode Element(string id, string type, bool isNull = true, double width = 40) => new() {
		Id = id, Type = type, Width = width, Height = 30, Properties = { new DesignerPropertyInfo { Name = "Source", IsNull = isNull } }
	};

	[Fact]
	public void AVisibleElementThatDrawsNothing_HasAnOutline()
	{
		var root = new DesignerElementNode { Type = "Grid", Width = 100, Height = 100 };
		var panel = Element("panel", "StackPanel");
		panel.Children.Add(Element("nested", "Image"));
		var hidden = Element("hidden", "Image");
		hidden.IsVisible = false;
		var designTimeHidden = Element("eye", "Image");
		designTimeHidden.IsDesignTimeHidden = true;
		root.Children.AddRange([Element("empty", "Image"), Element("picture", "Image", isNull: false), Element("flat", "Image", width: 0),
			Element("media", "MediaElement"), hidden, designTimeHidden, panel]);

		var images = new List<DesignerElementNode>();
		WpfSurfaceDesignerControl.CollectUndrawn(root, images, showsWindowsForms: true);
		Assert.Equal(["empty", "media", "nested"], images.Select(image => image.Id));
	}

	[Theory]
	[InlineData(true, "empty")]
	[InlineData(false, "empty filled")]
	public void AWindowsFormsHostThatDrawsNothing_HasAnOutline(bool showsWindowsForms, string outlined)
	{
		var root = new DesignerElementNode { Type = "Grid", Width = 100, Height = 100 };
		var filled = Element("filled", "WindowsFormsHost");
		filled.Children.Add(Element("control", "TreeView", width: 0));
		root.Children.AddRange([Element("empty", "WindowsFormsHost"), filled]);

		var undrawn = new List<DesignerElementNode>();
		WpfSurfaceDesignerControl.CollectUndrawn(root, undrawn, showsWindowsForms);
		Assert.Equal(outlined, string.Join(" ", undrawn.Select(node => node.Id)));
	}
}
