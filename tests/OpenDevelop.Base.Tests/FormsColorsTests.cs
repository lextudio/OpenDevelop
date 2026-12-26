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
		Assert.Throws<System.ArgumentException>(() => FormsColors.ToText(new DesignerBrushInfo { Kind = BrushEditModel.LinearKind }));
	}
}
