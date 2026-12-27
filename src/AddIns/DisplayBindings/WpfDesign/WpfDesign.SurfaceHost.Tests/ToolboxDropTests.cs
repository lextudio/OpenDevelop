using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What a drop from the Toolbox, a paste and a wrap write.</summary>
public sealed class ToolboxDropTests
{
	const string Names = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
	const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

	static DesignerToolboxItemInfo Item(string type, string xamlNamespace = Presentation) => new() { Name = type, DisplayName = type, TypeName = type, XamlNamespace = xamlNamespace };

	static async Task<string> After(DesignerDocumentSnapshot snapshot, Func<WpfSurfaceHostClient, DesignerSessionState, CancellationToken, Task<DesignerSessionState>> edit)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var edited = await edit(client, opened, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		return (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
	}

	static string Id(DesignerSessionState state, string name)
	{
		string? Find(DesignerElementNode node) => node.Name == name ? node.Id : node.Children.Select(Find).FirstOrDefault(id => id != null);
		return Find(state.Tree!) ?? throw new InvalidOperationException(name);
	}

	/// <summary>A project that brings its own WPF has a copy of PresentationFramework beside its output. The host once loaded that copy
	/// too, and a shape, whose Toolbox item names the assembly, then failed with "An item with the same key has already been added".</summary>
	[Theory]
	[InlineData("Rectangle")]
	[InlineData("Ellipse")]
	[InlineData("Line")]
	[InlineData("Path")]
	public async Task AShape_CanBeDropped_WhenTheProjectHasItsOwnCopyOfWpf(string shape)
	{
		var output = Directory.CreateTempSubdirectory("wpf-shape").FullName;
		try
		{
			var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, $"<Canvas {Names} Width=\"200\" Height=\"100\" />");
			var beside = Path.GetDirectoryName(typeof(System.Windows.FrameworkElement).Assembly.Location)!;
			foreach (var name in new[] { "PresentationFramework.dll", "PresentationCore.dll", "WindowsBase.dll" })
			{
				File.Copy(Path.Combine(beside, name), Path.Combine(output, name));
				snapshot.ReferencedAssemblyPaths.Add(Path.Combine(output, name));
			}
			var text = await After(snapshot, (client, opened, token) => client.AddElementAsync(1, opened.Tree!.Id,
				Item(shape, "clr-namespace:System.Windows.Shapes;assembly=PresentationFramework"), "", 10, 10, cancellationToken: token));
			Assert.Contains("<" + shape, text, StringComparison.Ordinal);
		}
		finally
		{
			Directory.Delete(output, recursive: true);
		}
	}

	/// <summary>Everything in the Toolbox's group of all WPF controls; <see cref="WindowsFormsHostTests"/> has the one that is missing.</summary>
	[Fact]
	public async Task EachControl_CanBeDropped()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(110));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var version = 0;
		var failed = new System.Collections.Generic.List<string>();
		foreach (var name in "Border Button Calendar Canvas CheckBox ComboBox ContentControl DataGrid DatePicker DockPanel DocumentViewer Ellipse Expander Frame Grid GridSplitter GroupBox Image InkCanvas Label Line ListBox ListView MediaElement Menu PasswordBox Path Polyline ProgressBar RadioButton Rectangle RichTextBox ScrollBar ScrollViewer Separator Slider StackPanel StatusBar TabControl TextBlock TextBox ToolBar ToolBarPanel ToolBarTray TreeView Viewbox Viewport3D WebBrowser WrapPanel".Split(' '))
		{
			var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(++version, $"<Canvas {Names} Width=\"300\" Height=\"200\" />"), timeout.Token);
			var item = name is "Ellipse" or "Line" or "Path" or "Polyline" or "Rectangle" ? Item(name, "clr-namespace:System.Windows.Shapes;assembly=PresentationFramework") : Item(name);
			var added = await client.AddElementAsync(version, opened.Tree!.Id, item, "", 10, 20, cancellationToken: timeout.Token);
			var node = added.Tree?.Children.SingleOrDefault();
			TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {added.Accepted} {added.Error} {node?.Type} {node?.X},{node?.Y} {node?.Width}x{node?.Height} " + string.Join("; ", added.Diagnostics.Select(diagnostic => diagnostic.Message)));
			if (!added.Accepted || node?.Type != name || !(node.Width > 0 && node.Height > 0) || added.Diagnostics.Any(diagnostic => diagnostic.Severity == "Error"))
				failed.Add(name);
		}
		Assert.Empty(failed);
	}

	[Theory]
	[InlineData("")]
	[InlineData(" xmlns:local=\"clr-namespace:CustomControlFixture\"")]
	public async Task AControlOfTheProject_IsWrittenAsAuthorsDo(string declared)
	{
		var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, $"<Canvas {Names}{declared} Width=\"200\" Height=\"100\" />");
		snapshot.ProjectAssemblyPath = WpfSurfaceHostRpcTests.CustomControlFixtureDll();
		var text = await After(snapshot, (client, opened, token) => client.AddElementAsync(1, opened.Tree!.Id,
			Item("GreetingBadge", "clr-namespace:CustomControlFixture;assembly=CustomControlFixture"), "", 10, 10, cancellationToken: token));
		TestContext.Current.TestOutputHelper?.WriteLine(text);
		if (declared.Length > 0)
			Assert.Contains("<local:GreetingBadge", text, StringComparison.Ordinal);
		// A project's own assembly is not named in its XAML.
		Assert.DoesNotContain("assembly=CustomControlFixture", text, StringComparison.Ordinal);
		// And the page opens again.
		snapshot.Files.Single().Text = text;
		await After(snapshot, (client, opened, token) => Task.FromResult(opened));
	}

	[Theory]
	[InlineData("Canvas", "")]
	[InlineData("Grid", "<Grid.ColumnDefinitions><ColumnDefinition /><ColumnDefinition /><ColumnDefinition /></Grid.ColumnDefinitions>")]
	public async Task ADrop_WritesWholeNumbers(string container, string content)
	{
		foreach (var x in new[] { 12.34, 110.4, 190.7 })
		{
			var text = await After(WpfSurfaceHostRpcTests.Snapshot(1, $"<{container} {Names} Width=\"200\" Height=\"100\">{content}</{container}>"),
				(client, opened, token) => client.AddElementAsync(1, opened.Tree!.Id, Item("Button"), "", x, 20.6, cancellationToken: token));
			var button = Regex.Match(text, "<Button[^>]*>").Value;
			Assert.NotEmpty(button);
			Assert.DoesNotMatch("[0-9]\\.[0-9]", button);
			Assert.DoesNotContain("Grid.Row=", button, StringComparison.Ordinal);
			if (x < 60)
				Assert.DoesNotContain("Grid.Column=", button, StringComparison.Ordinal);
		}
	}

	[Theory]
	// A TextBlock has no size of its own when it is only dropped.
	[InlineData("Canvas", "Button", "", "140", "52")]
	[InlineData("Grid", "TextBlock", "", "140", "52")]
	[InlineData("Canvas", "Button", "<Canvas.LayoutTransform><ScaleTransform ScaleX=\"2\" ScaleY=\"2\" /></Canvas.LayoutTransform>", "70", "26")]
	public async Task ADrawnElement_HasTheSizeOfTheRectangle(string container, string type, string content, string width, string height)
	{
		var text = await After(WpfSurfaceHostRpcTests.Snapshot(1, $"<Grid {Names} Width=\"800\" Height=\"400\"><{container} x:Name=\"box\" Width=\"300\" Height=\"150\">{content}</{container}></Grid>"),
			(client, opened, token) => client.AddElementAsync(1, Id(opened, "box"), Item(type), "", 12, 34, new DesignerDropTarget { Size = [140, 52] }, token));
		var drawn = Regex.Match(text, $"<{type}[^>]*>").Value;
		Assert.Contains($" Width=\"{width}\"", drawn, StringComparison.Ordinal);
		Assert.Contains($" Height=\"{height}\"", drawn, StringComparison.Ordinal);
		if (container == "Canvas")
			Assert.Contains(content.Length > 0 ? "Canvas.Left=\"6\"" : "Canvas.Left=\"12\"", drawn, StringComparison.Ordinal);
	}

	[Theory]
	// Stretched, and in the second column: the Grid is there now, and the button still fills it.
	[InlineData("<Button x:Name=\"b\" Grid.Column=\"1\" />", "<Grid Grid.Column=\"1\">", "<Button x:Name=\"b\" />")]
	[InlineData("<Button x:Name=\"b\" Margin=\"5\" HorizontalAlignment=\"Left\" Width=\"30\" />", "<Grid HorizontalAlignment=\"Left\" Margin=\"5,5,5,5\">", "<Button x:Name=\"b\" Width=\"30\" />")]
	public async Task WrapInGrid_AddsNoSizeAndNoMargin(string button, string grid, string inside)
	{
		var text = await After(WpfSurfaceHostRpcTests.Snapshot(1, $"""
			<Grid {Names} Width="200" Height="100">
			  <Grid.ColumnDefinitions><ColumnDefinition /><ColumnDefinition /></Grid.ColumnDefinitions>
			  {button}
			</Grid>
			"""), async (client, opened, token) => {
				DesignerElementNode Button(DesignerSessionState state) => All(state.Tree!).Single(node => node.Name == "b");
				var wrapped = await client.WrapElementsAsync(1, [Id(opened, "b")], "Grid", token);
				Assert.True(wrapped.Accepted, wrapped.Error);
				var (before, after) = (Button(opened), Button(wrapped));
				Assert.Equal((before.X, before.Y, before.Width, before.Height), (after.X, after.Y, after.Width, after.Height));
				return wrapped;
			});
		Assert.Equal(Attributes(grid), Attributes(Regex.Matches(text, "<Grid( [^>]*)?>").Last().Value));
		Assert.Equal(Attributes(inside), Attributes(Regex.Match(text, "<Button[^>]*>").Value));
	}

	[Fact]
	public async Task APastedCopy_LiesBesideItsOriginal()
	{
		var text = await After(WpfSurfaceHostRpcTests.Snapshot(1, $"""
			<Canvas {Names} Width="400" Height="300">
			  <Button x:Name="near" Canvas.Left="20" Canvas.Top="30" />
			  <Button x:Name="far" Canvas.Right="20" Canvas.Bottom="30" />
			  <Button x:Name="none" />
			  <Grid x:Name="cells" />
			</Canvas>
			"""), async (client, opened, token) => {
				var copied = await client.CopyElementsAsync(1, [Id(opened, "near"), Id(opened, "far"), Id(opened, "none")], token);
				return await client.PasteElementsAsync(1, opened.Tree!.Id, copied.Snippets.ToArray(), token);
			});
		string Copy(string name) => Regex.Match(text, "<Button[^>]*x:Name=\"" + name + "1\"[^>]*>").Value;
		Assert.Contains("Canvas.Left=\"30\"", Copy("near"), StringComparison.Ordinal);
		Assert.Contains("Canvas.Top=\"40\"", Copy("near"), StringComparison.Ordinal);
		Assert.Contains("Canvas.Right=\"10\"", Copy("far"), StringComparison.Ordinal);
		Assert.Contains("Canvas.Bottom=\"20\"", Copy("far"), StringComparison.Ordinal);
		Assert.Contains("Canvas.Left=\"10\"", Copy("none"), StringComparison.Ordinal);
		Assert.Contains("Canvas.Top=\"10\"", Copy("none"), StringComparison.Ordinal);
	}

	static string Attributes(string element) => string.Join(" ", element.Trim('<', '>', '/', ' ').Split(' ').OrderBy(part => part, StringComparer.Ordinal));

	static System.Collections.Generic.IEnumerable<DesignerElementNode> All(DesignerElementNode node) => node.Children.SelectMany(All).Prepend(node);
}
