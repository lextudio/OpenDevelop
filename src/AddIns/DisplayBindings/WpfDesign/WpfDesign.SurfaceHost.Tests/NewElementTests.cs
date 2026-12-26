using System.Text.RegularExpressions;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What a control of the Toolbox is written as, and which properties of an element are offered.</summary>
public sealed class NewElementTests
{
	const string Xaml = """
		<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="800" Height="600">
		  <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions>
		  <TextBox x:Name="box"/>
		  <ListBox x:Name="list"/>
		</Grid>
		""";

	[Fact]
	public async Task NewControls_HaveTheSizeAndTheTextOfTheirType()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		foreach (var (type, width, height, text) in new (string, string?, string?, string?)[] {
			("Button", "75", "23", "Button"), ("ToggleButton", "75", "23", "ToggleButton"), ("Label", null, null, "Label"),
			("CheckBox", null, null, "CheckBox"), ("RadioButton", null, null, "RadioButton"), ("TextBlock", null, null, null),
			("TextBox", "120", "20", null), ("ComboBox", "120", "20", null), ("Rectangle", "120", "100", null), ("Image", "100", "100", null),
			("Canvas", "120", "100", null), ("Border", "120", "100", null), ("ListBox", "120", "100", null), ("ScrollViewer", "120", "100", null) }) {
			var item = new DesignerToolboxItemInfo { TypeName = type, XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation" };
			var added = await client.AddElementAsync(1, opened.Tree!.Id, item, "new" + type, 120, 130, cancellationToken: timeout.Token);
			Assert.True(added.Accepted, type + ": " + added.Error);
			var xaml = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
			var tag = Assert.Single(Regex.Matches(xaml, "<" + type + "\\b[^>]*x:Name=\"new" + type + "\"[^>]*>")).Value;
			string? Attribute(string name) => Regex.Match(tag, "\\s" + name + "=\"([^\"]*)\"") is { Success: true } match ? match.Groups[1].Value : null;
			Assert.True((width, height, text) == (Attribute("Width"), Attribute("Height"), Attribute("Content")), tag);
			// Where it was dropped, in the first of the two columns.
			Assert.True(Attribute("Margin") == "120,130,0,0" && Attribute("HorizontalAlignment") == "Left" && Attribute("VerticalAlignment") == "Top"
				&& Attribute("Grid\\.ColumnSpan") == null, tag);
		}
	}

	[Fact]
	public async Task PropertiesThatXamlCannotSet_AreNotOfferedAndRefused()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		string[] Names(DesignerElementNode node) => node.Properties.Select(property => property.Name).ToArray();
		var (grid, box, list) = (opened.Tree!, opened.Tree!.Children[0], opened.Tree.Children[1]);

		var hidden = new[] { "ActualWidth", "ActualHeight", "IsVisible", "IsLoaded", "IsFocused", "IsMouseOver", "DesiredSize", "IsSealed", "CanUndo",
			"LineCount", "PersistId", "HasAnimatedProperties", "RenderSize", "TemplatedParent", "BitmapEffect" };
		Assert.DoesNotContain("IsItemsHost", Names(grid));
		Assert.False((await client.SetPropertyAsync(1, grid.Id, "IsItemsHost", "True", timeout.Token)).Accepted);
		Assert.Empty(Names(box).Intersect(hidden));
		Assert.Empty(new[] { "Text", "Width", "Margin", "Background", "IsReadOnly", "Style", "Triggers" }.Except(Names(box)));
		Assert.Empty(new[] { "Children", "ColumnDefinitions", "RowDefinitions" }.Except(Names(grid)));
		Assert.Contains("Items", Names(list));

		foreach (var (name, value) in new[] { ("ActualWidth", "50"), ("IsVisible", "False"), ("RenderSize", "5,5") })
			Assert.False((await client.SetPropertyAsync(1, box.Id, name, value, timeout.Token)).Accepted, name);
		Assert.Equal(Xaml, Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text);
	}
}
