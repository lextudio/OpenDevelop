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
	public void Events_are_listed_only_while_they_show()
		=> WpfTestChild.Run("-method", "*PropertyPadRowsChildTests.Events_are_listed_only_while_they_show");

	[Fact]
	public void A_name_without_the_searched_text_stays_as_it_is()
		=> WpfTestChild.Run("-method", "*PropertyPadRowsChildTests.A_name_without_the_searched_text_stays_as_it_is");

	[Fact]
	public void The_place_stays_while_new_rows_get_their_height()
		=> WpfTestChild.Run("-method", "*PropertyPadRowsChildTests.The_place_stays_while_new_rows_get_their_height");

	[Fact]
	public void A_list_shows_its_value_in_full_height()
		=> WpfTestChild.Run("-method", "*PropertyPadRowsChildTests.A_list_shows_its_value_in_full_height");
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
	public void A_name_without_the_searched_text_stays_as_it_is()
	{
		OnlyInChild();
		var name = new PropertyNameText { Text = "KeyDown" };
		foreach (var (search, parts) in new[] { ("down", 3), ("Name", 1), ("", 1), ("key", 3), (null, 1) }) {
			name.HighlightedText = search;
			Assert.Equal("KeyDown", name.Text);
			Assert.Equal((search, parts), (search, name.Inlines.Count));
		}
	}

	sealed class First { public event EventHandler? Closed { add { } remove { } } public event EventHandler? Activated { add { } remove { } } }
	sealed class Second { public event EventHandler? Moved { add { } remove { } } }

	[UIFact]
	public void Events_are_listed_only_while_they_show()
	{
		OnlyInChild();
		var grid = new PropertyGrid();
		PropertyPadLook.Prepare(grid);
		var list = new ItemsControl();
		PropertyPadLook.PrepareEvents(grid, list);
		var changes = 0;
		((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged += (_, _) => changes++;
		string[] Shown() => list.Items.OfType<EventItem>().Select(item => item.Name).ToArray();

		grid.SelectedObject = new First();
		grid.SelectedObject = new Second();
		grid.SelectedObject = new First();
		Assert.Equal(2, grid.Events.Count);
		Assert.Equal(0, changes);
		Assert.Empty(Shown());

		grid.ViewMode = PropertyGridMode.Events;
		Assert.Equal(new[] { "Activated", "Closed" }, Shown());
		grid.SelectedObject = new Second();
		Assert.Equal(new[] { "Moved" }, Shown());
		grid.SelectedObject = new First();
		grid.Filter = "clo";
		Assert.Equal(new[] { "Closed" }, Shown());
		grid.Filter = "";
		grid.IsCategorized = !grid.IsCategorized;
		Assert.Equal(new[] { "Activated", "Closed" }, Shown());

		grid.ViewMode = PropertyGridMode.Properties;
		Assert.Empty(Shown());
	}

	[UIFact]
	public void A_list_shows_its_value_in_full_height()
	{
		OnlyInChild();
		foreach (var theme in new[] { "Light", "Dark" }) {
			var box = new ComboBox { ItemsSource = new[] { "NoWrap" }, SelectedIndex = 0, FontSize = 12 };
			var root = new Border { Child = box, Width = 120, Height = PropertyPadLook.RowHeight };
			root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme." + theme + ".xaml", UriKind.Relative) });
			PropertyPadLook.FitCells(box);
			root.Measure(new Size(120, PropertyPadLook.RowHeight));
			root.Arrange(new Rect(0, 0, 120, PropertyPadLook.RowHeight));
			root.UpdateLayout();
			var shown = Assert.IsType<ContentPresenter>(box.Template.FindName("contentPresenter", box));
			var line = new TextBlock { Text = "NoWrap", FontSize = 12, FontFamily = box.FontFamily };
			line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			Assert.Equal(PropertyPadLook.CellHeight, box.ActualHeight);
			// What is cut off still counts in the height of the element itself.
			var room = box.ActualHeight - shown.Margin.Top - shown.Margin.Bottom;
			Assert.True(line.DesiredSize.Height > 0 && room >= line.DesiredSize.Height, theme + ": the text has " + room + " of " + line.DesiredSize.Height);
		}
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
