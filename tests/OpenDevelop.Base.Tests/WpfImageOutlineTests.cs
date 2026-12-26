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
	public void OnlyAVisibleImageWithoutASource_HasAnOutline()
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
		WpfSurfaceDesignerControl.CollectImagesWithoutSource(root, images);
		Assert.Equal(["empty", "nested"], images.Select(image => image.Id));
	}
}
