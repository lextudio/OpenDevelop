using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What was found by opening the XAML of real projects: pages that did not open, and pages that one edit elsewhere changed.</summary>
public sealed class OpenRealDocumentsTests
{
	const string Namespaces = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

	static async Task<string> SaveAfterAnEdit(string xaml)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.DoesNotContain(opened.Diagnostics, item => item.Severity == "Error");
		Assert.Equal(xaml, (await client.FlushAsync(1, timeout.Token)).Files.Single().Text);
		var edited = await client.SetPropertyAsync(1, opened.Tree!.Id, "Tag", "edited", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		return (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
	}

	[Fact]
	public async Task AStoryboardOrDocumentWrittenAsTheOnlyContent_StaysAsItIsWritten()
	{
		const string content = """
			  <Grid.Triggers>
			    <EventTrigger RoutedEvent="Grid.Loaded">
			      <BeginStoryboard>
			        <!-- fades in -->
			        <Storyboard>
			          <DoubleAnimation Storyboard.TargetProperty="Opacity" From="0" To="1" Duration="0:0:1" />
			        </Storyboard>
			      </BeginStoryboard>
			    </EventTrigger>
			  </Grid.Triggers>
			  <FlowDocumentScrollViewer>
			    <FlowDocument>
			      <Paragraph>text</Paragraph>
			    </FlowDocument>
			  </FlowDocumentScrollViewer>
			</Grid>
			""";
		Assert.Equal($"<Grid {Namespaces} Tag=\"edited\">\n{content}", await SaveAfterAnEdit($"<Grid {Namespaces}>\n{content}"));
	}

	[Fact]
	public async Task ARootWithAPrefix_GetsNoSecondNameForTheDefaultNamespace()
	{
		var root = $"<w:Grid xmlns:w=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" {Namespaces}";
		const string content = ">\n  <Button Content=\"{Binding Name}\" />\n</w:Grid>";
		Assert.Equal(root + " Tag=\"edited\"" + content, await SaveAfterAnEdit(root + content));
	}

	/// <summary>The property element may name the class that declares the property. For a control two classes away from it, a second
	/// element was written while the first one was read.</summary>
	[Fact]
	public async Task APropertyElementNamedAfterADistantBaseClass_StaysAsItIsWritten()
	{
		const string outline = " xmlns:o=\"clr-namespace:ICSharpCode.WpfDesign.Designer.OutlineView;assembly=ICSharpCode.WpfDesign.Designer\"";
		const string content = """
			>
			  <o:OutlineTreeView>
			    <ItemsControl.ItemContainerStyle>
			      <Style TargetType="TreeViewItem">
			        <Setter Property="IsSelected"
			                Value="True" />
			      </Style>
			    </ItemsControl.ItemContainerStyle>
			  </o:OutlineTreeView>
			</Grid>
			""";
		Assert.Equal($"<Grid {Namespaces}{outline} Tag=\"edited\"{content}", await SaveAfterAnEdit($"<Grid {Namespaces}{outline}{content}"));
	}

	[Fact]
	public async Task APanelThatPreservesWhitespace_Opens()
	{
		const string content = """
			>
			  <StackPanel>
			    <Button />
			  </StackPanel>
			  <TextBlock> two  spaces </TextBlock>
			  <TextBlock> <Run>a</Run> <Run>b</Run> </TextBlock>
			</StackPanel>
			""";
		Assert.Equal($"<StackPanel {Namespaces} xml:space=\"preserve\" Tag=\"edited\"{content}", await SaveAfterAnEdit($"<StackPanel {Namespaces} xml:space=\"preserve\"{content}"));
	}

	[Fact]
	public async Task ATraceLevelInABinding_IsReadAsAnAttachedProperty()
	{
		const string trace = " xmlns:diag=\"clr-namespace:System.Diagnostics;assembly=WindowsBase\"";
		const string content = """
			>
			  <TextBlock Text="{Binding Name, diag:PresentationTraceSources.TraceLevel=High}" />
			  <Button Content="{Binding Path=Name, PresentationTraceSources.TraceLevel=High,
			      RelativeSource={RelativeSource AncestorType={x:Type UserControl}}}" />
			</Grid>
			""";
		Assert.Equal($"<Grid {Namespaces}{trace} Tag=\"edited\"{content}", await SaveAfterAnEdit($"<Grid {Namespaces}{trace}{content}"));
	}

	/// <summary>The output of a project that brings its own WPF has copies of all WPF assemblies. Loaded a second time, a Storyboard was
	/// "not a valid value for property 'Storyboard'" as soon as a control used one.</summary>
	[Fact]
	public async Task CopiesOfWpfInTheProjectsOutput_AreNotLoadedASecondTime()
	{
		var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, $"""
			<Grid {Namespaces} xmlns:media="clr-namespace:System.Windows.Media;assembly=PresentationCore">
			  <Border><Border.Background><media:SolidColorBrush Color="Red" /></Border.Background></Border>
			</Grid>
			""");
		var copies = Directory.CreateTempSubdirectory("od-wpf-copies").FullName;
		try
		{
			foreach (var name in new[] { "WindowsBase.dll", "PresentationCore.dll", "PresentationFramework.dll", "System.Xaml.dll" })
			{
				var copy = Path.Combine(copies, name);
				File.Copy(Path.Combine(Path.GetDirectoryName(WpfSurfaceHostRpcTests.HostDll())!, name), copy);
				snapshot.ReferencedAssemblyPaths.Add(copy);
			}
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
			using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
			var opened = await client.OpenAsync(snapshot, timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			Assert.DoesNotContain(opened.Diagnostics, item => item.Severity == "Error");
		}
		finally
		{
			Directory.Delete(copies, true);
		}
	}

	[Fact]
	public async Task ATypeOfTheProject_WithoutAProject_IsNamedInTheMessage()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, $"""
			<Grid {Namespaces} xmlns:local="clr-namespace:MyApp">
			  <local:Gauge />
			</Grid>
			"""), timeout.Token);
		var messages = string.Join("\n", opened.Diagnostics.Select(item => item.Message).Append(opened.Error));
		Assert.Contains("local:Gauge", messages, StringComparison.Ordinal);
		Assert.DoesNotContain("assemblyName", messages, StringComparison.Ordinal);
	}

	/// <summary>The project's output has both libraries, but they are loaded from bytes and the runtime did not find the second one.</summary>
	[Fact]
	public async Task AClassWhoseBaseIsInASecondLibrary_IsFound()
	{
		var folder = Directory.CreateTempSubdirectory("od-wpf-libraries").FullName;
		try
		{
			var name = "OdFirst" + Guid.NewGuid().ToString("N");
			var second = new PersistedAssemblyBuilder(new AssemblyName(name + "Base"), typeof(object).Assembly);
			var parent = second.DefineDynamicModule("m").DefineType("Second.Parent", TypeAttributes.Public).CreateType();
			var first = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
			first.DefineDynamicModule("m").DefineType("First.Child", TypeAttributes.Public, parent).CreateType();
			var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, $"""<Grid {Namespaces} xmlns:f="clr-namespace:First;assembly={name}"><Grid.Resources><f:Child x:Key="child" /></Grid.Resources></Grid>""");
			foreach (var (assembly, file) in new[] { (first, name), (second, name + "Base") })
			{
				assembly.Save(Path.Combine(folder, file + ".dll"));
				snapshot.ReferencedAssemblyPaths.Add(Path.Combine(folder, file + ".dll"));
			}
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
			using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
			var opened = await client.OpenAsync(snapshot, timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			Assert.DoesNotContain(opened.Diagnostics, item => item.Severity == "Error");
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	/// <summary>WPF refuses these when the program loads the page; the pad wrote them and showed the old value.</summary>
	[Fact]
	public async Task AValueThatThePropertyRefuses_IsNotWritten()
	{
		var xaml = $"<Grid {Namespaces}><Border x:Name=\"border\" /><Button x:Name=\"button\" /><DataGrid x:Name=\"grid\" /></Grid>";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		foreach (var (element, property, value) in new[] { (0, "Width", "-7"), (0, "BorderThickness", "-3"), (0, "Grid.ColumnSpan", "0"), (0, "Grid.Row", "-7"),
			(1, "FontSize", "0"), (2, "ColumnHeaderHeight", "-7"), (2, "ColumnHeaderHeight", "-0.25"), (2, "RowHeight", "-7") })
		{
			var refused = await client.SetPropertyAsync(1, opened.Tree!.Children[element].Id, property, value, timeout.Token);
			Assert.False(refused.Accepted, property + "=" + value);
			Assert.Equal($"'{value}' is not a valid value for property '{property}'.", refused.Error);
		}
		Assert.Equal(xaml, (await client.FlushAsync(1, timeout.Token)).Files.Single().Text);
		foreach (var (element, property, value) in new[] { (0, "Margin", "-3,0,0,-7"), (0, "Width", "NaN"), (0, "Grid.Row", "7"), (0, "Background", "Red"),
			(1, "FontSize", "1"), (2, "ColumnHeaderHeight", "30") })
		{
			var taken = await client.SetPropertyAsync(1, opened.Tree!.Children[element].Id, property, value, timeout.Token);
			Assert.True(taken.Accepted, property + "=" + value + ": " + taken.Error);
		}
	}

	[Fact]
	public async Task ValuesThatTheInstanceDoesNotHave_AreShownAsTheyAreWritten()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1,
			$"<Window {Namespaces} WindowStartupLocation=\"CenterScreen\"><StackPanel><CheckBox IsChecked=\"{{x:Null}}\" /><Frame Content=\"plain\" /></StackPanel></Window>"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Property(DesignerElementNode node, string name) => node.Properties.Single(item => item.Name == name);
		var panel = opened.Tree!.Children[0];
		Assert.Equal(("Null", "", false), (Property(panel.Children[0], "IsChecked").Kind, Property(panel.Children[0], "IsChecked").Value, Property(panel.Children[0], "IsChecked").IsReadOnly));
		Assert.Equal(("String", "plain"), (Property(panel.Children[1], "Content").Kind, Property(panel.Children[1], "Content").Value));
		Assert.Equal(("Enum", "CenterScreen"), (Property(opened.Tree, "WindowStartupLocation").Kind, Property(opened.Tree, "WindowStartupLocation").Value));
	}

	/// <summary>The converter of the type double refused "Auto" and "10cm", which WPF takes for a length.</summary>
	[Fact]
	public async Task Lengths_AreWrittenAsTheyAreTyped()
	{
		var xaml = $"<Grid {Namespaces}><Grid.RowDefinitions><RowDefinition /><RowDefinition /></Grid.RowDefinitions>"
			+ "<Canvas><Button Width=\"5\" Canvas.Top=\"1cm\" /></Canvas></Grid>";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		DesignerElementNode Button() => state.Tree!.Children[0].Children[0];
		Assert.InRange(Button().Y, 37.7, 37.9);
		foreach (var (property, value, shown) in new[] { ("Width", "Auto", "Auto"), ("Width", "10cm", "10cm"), ("Height", "2in", "2in"), ("MaxHeight", "300", "300"),
			("FontSize", "12pt", "12pt"), ("Canvas.Left", "1cm", "") })
		{
			state = await client.SetPropertyAsync(1, Button().Id, property, value, timeout.Token);
			Assert.True(state.Accepted, property + "=" + value + ": " + state.Error);
			Assert.Contains($" {property}=\"{value}\"", (await client.FlushAsync(1, timeout.Token)).Files.Single().Text);
			if (shown.Length == 0)
				continue;
			var info = Button().Properties.Single(item => item.Name == property);
			Assert.Equal(("Number", "Length", shown), (info.Kind, info.EditorKind, info.Value));
		}
		Assert.InRange(Button().Width, 377.9, 378);
		Assert.InRange(Button().X, 37.7, 37.9);
		// The limits are those of the property's own check, so that the pad can tell a wrong text before it is written.
		(double?, bool, double?, bool) Limits(string property)
		{
			var info = Button().Properties.Single(item => item.Name == property);
			return (info.LengthMinimum, info.LengthAboveMinimum, info.LengthMaximum, info.LengthRefusesAuto);
		}
		Assert.Equal((0, false, double.MaxValue, false), Limits("Width"));
		Assert.Equal((0, false, double.MaxValue, true), Limits("MinWidth"));
		Assert.Equal((0, false, null, true), Limits("MaxHeight"));
		var (smallest, isAbove, largest, refusesAuto) = Limits("FontSize");
		Assert.Equal((0, true, true), (smallest, isAbove, refusesAuto));
		Assert.Equal(160000, largest);
		// Not every length can be automatic, and other text is no length.
		foreach (var (property, value) in new[] { ("MaxWidth", "Auto"), ("Width", "-1cm"), ("Width", "1abc") })
			Assert.False((await client.SetPropertyAsync(1, Button().Id, property, value, timeout.Token)).Accepted, property + "=" + value);

		state = await client.SetGridTracksAsync(1, state.Tree!.Id, true, new[] { new DesignerCollectionItemEdit { SourceIndex = 0, Text = "1cm" }, new DesignerCollectionItemEdit { SourceIndex = 1, Text = "2*" } }, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(new[] { "1cm", "2*" }, state.Tree!.Properties.Single(item => item.Name == "RowDefinitions").CollectionItems);
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
		Assert.Contains("Height=\"1cm\"", text);
		Assert.Contains("Height=\"2*\"", text);
	}
}
