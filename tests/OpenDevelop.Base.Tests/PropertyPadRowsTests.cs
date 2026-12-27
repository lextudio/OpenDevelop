using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The rows of the Properties pad after a click or an edit. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class PropertyPadRowsTests
{
	[Fact]
	public void The_mark_of_a_read_only_row_takes_its_value_away()
		=> WpfTestChild.Run("-method", "*PropertyPadRowsChildTests.The_mark_of_a_read_only_row_takes_its_value_away");

	[Fact]
	public void The_place_stays_while_new_rows_get_their_height()
		=> WpfTestChild.Run("-method", "*PropertyPadRowsChildTests.The_place_stays_while_new_rows_get_their_height");
}

public sealed class PropertyPadRowsChildTests
{
	sealed class Tracks : CustomTypeDescriptor
	{
		public int Resets;
		public override PropertyDescriptorCollection GetProperties() => new(new PropertyDescriptor[] { new Rows() });
		public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();
		public override object GetPropertyOwner(PropertyDescriptor? property) => this;

		sealed class Rows : PropertyDescriptor
		{
			public Rows() : base("RowDefinitions", null) { }
			public override Type ComponentType => typeof(Tracks);
			public override bool IsReadOnly => true;
			public override Type PropertyType => typeof(string);
			public override bool CanResetValue(object component) => true;
			public override object GetValue(object? component) => "30, *";
			public override void ResetValue(object component) => ((Tracks)component).Resets++;
			public override void SetValue(object? component, object? value) => throw new NotSupportedException();
			public override bool ShouldSerializeValue(object component) => true;
		}
	}

	static void OnlyInChild()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by PropertyPadRowsTests in a fresh process.");
	}

	[UIFact]
	public void The_mark_of_a_read_only_row_takes_its_value_away()
	{
		OnlyInChild();
		var tracks = new Tracks();
		var row = new PropertyGrid { SelectedObject = tracks }.Properties.OfType<PropertyItem>().Single();
		Assert.False(PropertyItemCommands.ResetValue.CanExecute(row, row));
		// The row is loaded again each time the pad is shown.
		PropertyPadLook.MarkWhatAnEditorSet(row);
		PropertyPadLook.MarkWhatAnEditorSet(row);
		Assert.False(row.IsDefaultValue);
		Assert.True(PropertyItemCommands.ResetValue.CanExecute(row, row));
		PropertyItemCommands.ResetValue.Execute(row, row);
		Assert.Equal(1, tracks.Resets);
	}

	[UIFact]
	public void The_place_stays_while_new_rows_get_their_height()
	{
		OnlyInChild();
		var rows = new Border { Height = 1000 };
		var viewer = new ScrollViewer { Content = rows, Width = 200, Height = 100 };
		void Layout()
		{
			for (var i = 0; i < 3; i++) {
				viewer.Measure(new Size(200, 100));
				viewer.Arrange(new Rect(0, 0, 200, 100));
				viewer.UpdateLayout();
			}
		}
		Layout();
		viewer.ScrollToVerticalOffset(600);
		Layout();
		Assert.Equal(600, viewer.VerticalOffset);

		var place = new ScrollPlace(viewer, () => viewer);
		place.Keep();
		rows.Height = 300;
		Layout();
		Assert.Equal(200, viewer.VerticalOffset);
		// A second answer comes before the rows of the first one have their height.
		place.Keep();
		rows.Height = 1000;
		Layout();
		Assert.Equal(600, viewer.VerticalOffset);

		// The user scrolls.
		place.Release();
		viewer.ScrollToVerticalOffset(50);
		rows.Height = 1100;
		Layout();
		Assert.Equal(50, viewer.VerticalOffset);
	}
}
