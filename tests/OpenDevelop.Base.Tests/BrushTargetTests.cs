using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class BrushTargetTests
{
	[Fact]
	public void SeveralElements_TakeTheBrushTogether()
	{
		var elements = new[] { new Element("#FFFF0000", BrushKinds.All, "Accent", "Common"), new Element("#FF0000FF", BrushKinds.Solid | BrushKinds.NoBrush, "Common") };
		var several = new DesignerMultiPropertyAdapter(elements);
		var target = BrushTarget.Of(several, several.GetProperties()["Fill"])!;

		Assert.True(target.IsMixed);
		Assert.Equal(BrushKinds.Solid | BrushKinds.NoBrush, target.Kinds);
		var model = target.CreateModel();
		Assert.Equal((BrushEditModel.NullKind, "Common"), (model.Kind, Assert.Single(model.ResourceKeys)));

		BrushEditing.ApplyScript(model, "color:#FF00FF00");
		target.Commit(model.ToInfo());
		Assert.All(elements, element => Assert.Equal("#FF00FF00", element.Brush.Color));
		Assert.False(BrushTarget.Of(several, several.GetProperties()["Fill"])!.IsMixed);
	}

	[Fact]
	public void AnElementWithoutABrushHost_HasNoTarget()
	{
		Assert.Null(BrushTarget.Of(new object(), new Element("#FFFF0000", BrushKinds.All).GetProperties()["Fill"]));
		Assert.Null(BrushTarget.Of(null, null));
	}

	sealed class Element(string color, BrushKinds kinds, params string[] resources) : CustomTypeDescriptor, IBrushEditorHost
	{
		public DesignerBrushInfo Brush { get; private set; } = new() { Kind = BrushEditModel.SolidKind, Color = color };
		public void SetBrush(string propertyName, DesignerBrushInfo brush) => Brush = propertyName == "Fill" ? brush : throw new ArgumentException(propertyName);
		public override PropertyDescriptorCollection GetProperties() => new([new FillProperty(this, kinds, resources)]);
		public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();
		public override object GetPropertyOwner(PropertyDescriptor? property) => this;
	}

	sealed class FillProperty(Element element, BrushKinds kinds, string[] resources) : PropertyDescriptor("Fill", null), IBrushProperty
	{
		public DesignerBrushInfo Brush => element.Brush;
		public IReadOnlyList<string> BrushResourceKeys => resources;
		public BrushKinds Kinds => kinds;
		public override Type ComponentType => typeof(Element);
		public override Type PropertyType => typeof(string);
		public override bool IsReadOnly => false;
		public override bool CanResetValue(object component) => false;
		public override object? GetValue(object? component) => element.Brush.Color;
		public override void ResetValue(object component) { }
		public override void SetValue(object? component, object? value) { }
		public override bool ShouldSerializeValue(object component) => true;
	}
}
