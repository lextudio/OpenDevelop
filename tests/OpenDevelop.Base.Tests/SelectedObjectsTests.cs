using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using ICSharpCode.SharpDevelop.Designer.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Properties pad shows for PropertyContainer.SelectedObjects, as the report designer sets it.</summary>
public class SelectedObjectsTests
{
	[Fact]
	public void SeveralObjects_ShareTheirProperties_AsOneUndoStep()
	{
		using var surface = new DesignSurface();
		var host = (IDesignerHost)surface.GetService(typeof(IDesignerHost))!;
		host.CreateComponent(typeof(Root));
		var first = (Item)host.CreateComponent(typeof(Item));
		var second = (Item)host.CreateComponent(typeof(OtherItem));
		(first.Text, second.Text, first.Width, second.Width) = ("one", "two", 10, 10);
		var steps = new List<bool>();
		host.TransactionClosed += (_, e) => steps.Add(e.TransactionCommitted);

		var shown = DesignerMultiPropertyAdapter.ForSelection([first, second])!;
		var properties = TypeDescriptor.GetProperties(shown);
		Assert.Equal(10, properties["Width"]!.GetValue(shown));
		Assert.Null(properties["Text"]!.GetValue(shown));
		// The title says once how many there are, and a row has the name that one object shows.
		Assert.Equal(("2 selected objects", ""), (TypeDescriptor.GetClassName(shown), TypeDescriptor.GetComponentName(shown)));
		Assert.Equal("Grid.Column", properties["Width"]!.DisplayName);
		Assert.Null(properties["Number"]); // belongs to one object only
		Assert.Null(properties["Extra"]);  // the other one has none

		properties["Text"]!.SetValue(shown, "both");
		Assert.Equal(("both", "both"), (first.Text, second.Text));
		Assert.Equal([true], steps);
	}

	[Fact]
	public void OneObjectOrNone_IsShownAsItself()
	{
		var item = new Item();
		Assert.Same(item, DesignerMultiPropertyAdapter.ForSelection([item]));
		Assert.Null(DesignerMultiPropertyAdapter.ForSelection([]));
		Assert.Null(DesignerMultiPropertyAdapter.ForSelection(null));
	}

	[Designer(typeof(RootDesigner), typeof(IRootDesigner))]
	public class Root : Component;

	public class RootDesigner : ComponentDesigner, IRootDesigner
	{
		public ViewTechnology[] SupportedTechnologies => [];
		public object GetView(ViewTechnology technology) => this;
	}

	[Designer(typeof(ComponentDesigner))]
	public class Item : Component
	{
		public string Text { get; set; } = "";
		[DisplayName("Grid.Column")] public int Width { get; set; }
		[MergableProperty(false)] public int Number { get; set; }
	}

	public class OtherItem : Item
	{
		public string Extra { get; set; } = "";
	}
}
