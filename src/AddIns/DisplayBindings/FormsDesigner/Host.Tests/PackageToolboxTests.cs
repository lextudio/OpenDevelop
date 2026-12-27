using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ICSharpCode.FormsDesigner.OutOfProcess;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The Toolbox shows the controls and components that a NuGet package lists, in the groups that it names, also those that are hidden from it by an attribute.</summary>
public sealed class PackageToolboxTests
{
	[Fact]
	public void ThePackage_NamesTheGroupsOfItsControlsAndComponents()
	{
		var folder = Directory.CreateTempSubdirectory("forms-toolbox").FullName;
		try
		{
			var assembly = FormsDesignerHostClientTests.CustomControlFixtureDll();
			var tools = Directory.CreateDirectory(Path.Combine(folder, "packages", "fixture", "1.0.0", "tools")).FullName;
			File.WriteAllText(Path.Combine(tools, "VisualStudioToolsManifest.xml"), """
				<FileList><File Reference="FormsDesigner.CustomControlFixture.dll">
				  <ToolboxItems UIFramework="WinForms" VSCategory="Greetings"><Item Type="FormsDesigner.CustomControlFixture.GreetingPanel" /></ToolboxItems>
				  <ToolboxItems UIFramework="WinForms" VSCategory="Parts"><Item Type="FormsDesigner.CustomControlFixture.ProjectComponent" />
				    <Item Type="FormsDesigner.CustomControlFixture.HiddenPanel" /></ToolboxItems>
				  <ToolboxItems UIFramework="WPF" VSCategory="Other"><Item Type="FormsDesigner.CustomControlFixture.FancyButton" /></ToolboxItems>
				</File></FileList>
				""");
			Directory.CreateDirectory(Path.Combine(folder, "obj"));
			File.WriteAllText(Path.Combine(folder, "obj", "project.assets.json"), $$"""
				{ "libraries": { "Fixture/1.0.0": { "path": "fixture/1.0.0", "files": ["tools/VisualStudioToolsManifest.xml"] } },
				  "packageFolders": { {{JsonSerializer.Serialize(Path.Combine(folder, "packages"))}}: {} } }
				""");
			var references = Directory.GetFiles(Path.GetDirectoryName(assembly)!, "*.dll").Where(path => path != assembly).ToArray();

			// The output has the System.Windows.Forms of OpenAvalon; Microsoft's is in the shared framework.
			var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
			var winForms = Path.Combine(runtime, "..", "..", "Microsoft.WindowsDesktop.App", Path.GetFileName(runtime), "System.Windows.Forms.dll");

			var found = new WinFormsProjectControlFinder().FindNew("", [assembly, .. references], File.Exists(winForms) ? winForms : "", Path.Combine(folder, "App.csproj"));

			Assert.Equal([("GreetingPanel", "Greetings"), ("HiddenPanel", "Parts"), ("ProjectComponent", "Parts")], found.Select(item => (item.Control.Name, item.Control.PackageGroup)));
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}
}
