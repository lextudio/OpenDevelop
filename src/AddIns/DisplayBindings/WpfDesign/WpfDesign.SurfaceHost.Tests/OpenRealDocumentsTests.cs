using System;
using System.IO;
using System.Linq;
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
}
