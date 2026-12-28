using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The event step of the WPF designer in an F# project: the method goes into the class that inherits the page's. Without such a
/// class the XAML must not name a method, since the program would build and then fail at its start.
/// </summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class FSharpEventHandlerTests(OpenDevelopAppFixture app)
{
	const string Xaml = """
		<Window x:Class="Sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <Grid><Button x:Name="okButton" Content="OK" /></Grid>
		</Window>
		""";
	const string Program = """
		module Program

		open System
		open Sample

		// type Main() = inherit MainWindow()
		type Main() = inherit MainWindow()

		[<EntryPoint; STAThread>]
		let main _ = 0

		""";

	[Fact]
	public async Task WpfEvent_CreatesTheMethodInTheSubclass_OrLeavesTheXaml()
	{
		// Below a fixture, where the settings of this repository apply.
		var directory = app.RegisterRunArtifactDirectory(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(app.MicrosoftWpfSampleSolutionPath)!, "obj", "events-" + Guid.NewGuid().ToString("N"))).FullName);
		var xamlPath = Path.Combine(directory, "MainWindow.xaml");
		var codePath = Path.Combine(directory, "Program.fs");
		var solutionPath = Path.Combine(directory, "Events.slnx");
		await File.WriteAllTextAsync(solutionPath, "<Solution><Project Path=\"Events.fsproj\" /></Solution>");
		await File.WriteAllTextAsync(Path.Combine(directory, "Events.fsproj"), """
			<Project Sdk="OpenAvalon.Sdk">
			  <PropertyGroup>
			    <TargetFramework>net11.0-windows</TargetFramework>
			    <OutputType>Exe</OutputType>
			    <UseWPF>true</UseWPF>
			  </PropertyGroup>
			  <ItemGroup><Compile Include="Program.fs" /></ItemGroup>
			</Project>
			""");
		await File.WriteAllTextAsync(xamlPath, Xaml);
		await File.WriteAllTextAsync(codePath, Program.Replace("\ntype Main() = inherit MainWindow()", ""));
		Assert.True((await app.ReopenSolutionAsync(solutionPath)).GetProperty("success").GetBoolean());
		await app.InvokeAsync("od.open-file", xamlPath);
		JsonElement status = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			status = await app.InvokeAsync("od.wpf-designer.status");
			return status.TryGetProperty("designerLoaded", out var loaded) && loaded.GetBoolean();
		}, TimeSpan.FromSeconds(120)), status.ToString());
		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		Assert.True((await app.InvokeAsync("od.wpf-designer.select", "okButton")).GetProperty("success").GetBoolean());

		var refused = await app.InvokeAsync("od.wpf-designer.properties-pad.bind-event", "Click");
		Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
		Assert.Contains("type Main() = inherit Sample.MainWindow()", refused.GetProperty("error").GetString());
		Assert.False((await app.InvokeAsync("od.wpf-designer.status")).GetProperty("canUndo").GetBoolean());
		await app.InvokeAsync("od.file.save", xamlPath);
		Assert.DoesNotContain("Click", await File.ReadAllTextAsync(xamlPath));

		await File.WriteAllTextAsync(codePath, Program);
		var bound = await app.InvokeAsync("od.wpf-designer.properties-pad.bind-event", "Click");
		Assert.True(bound.GetProperty("success").GetBoolean(), bound.ToString());
		// The method is an unsaved change, like the attribute in the XAML.
		Assert.DoesNotContain("okButton_Click", await File.ReadAllTextAsync(codePath));
		Assert.True((await app.InvokeAsync("od.file.save", codePath)).GetProperty("success").GetBoolean());
		Assert.Contains("""
			type Main() =
			    inherit MainWindow()
			    member this.okButton_Click(sender: obj, e: System.Windows.RoutedEventArgs) =
			        ~
			        ()

			[<EntryPoint; STAThread>]
			""".Replace("~", ""), await File.ReadAllTextAsync(codePath));
		await app.InvokeAsync("od.file.save", xamlPath);
		Assert.Contains("Click=\"okButton_Click\"", await File.ReadAllTextAsync(xamlPath));
		var build = await app.InvokeAsync("od.build-solution");
		Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());

		// One Undo takes back both.
		await app.InvokeAsync("od.open-file", xamlPath);
		await app.InvokeAsync("od.wpf-designer.activate-design");
		Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
		await app.InvokeAsync("od.file.save-all");
		Assert.DoesNotContain("Click", await File.ReadAllTextAsync(xamlPath));
		Assert.Equal(Program, await File.ReadAllTextAsync(codePath));
	}
}
