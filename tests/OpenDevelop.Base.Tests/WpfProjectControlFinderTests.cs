using System;
using System.IO;
using System.Linq;
using ICSharpCode.WpfDesign.AddIn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Which controls of a project get into the Toolbox of the WPF designer.</summary>
public sealed class WpfProjectControlFinderTests
{
	internal static void Compile(string path, string source, params string[] references)
	{
		var compilation = CSharpCompilation.Create(Path.GetFileNameWithoutExtension(path), [CSharpSyntaxTree.ParseText(source)],
			((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
				.Append(typeof(System.Windows.FrameworkElement).Assembly.Location).Append(typeof(System.Windows.UIElement).Assembly.Location)
				.Append(typeof(System.Windows.DependencyObject).Assembly.Location).DistinctBy(Path.GetFileName)
				.Concat(references).Select(file => MetadataReference.CreateFromFile(file)),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var result = compilation.Emit(path);
		Assert.True(result.Success, string.Join("\n", result.Diagnostics));
	}

	/// <summary>The view of a model often derives from a generic class of a library.</summary>
	[Fact]
	public void AControlWithAGenericBaseClass_IsFound()
	{
		var folder = Directory.CreateTempSubdirectory("wpf-toolbox").FullName;
		try
		{
			var library = Path.Combine(folder, "Library.dll");
			var project = Path.Combine(folder, "App.dll");
			Compile(library, """
				namespace Library {
					public class ViewBase<T> : System.Windows.Controls.UserControl { }
					[System.ComponentModel.ToolboxItem(false)] public class HiddenBase<T> : System.Windows.Controls.UserControl { }
				}
				""");
			Compile(project, """
				namespace App {
					public class Model { }
					public class OwnBase<T> : Library.ViewBase<T> { }
					public class ModelView : Library.ViewBase<Model> { }
					public class OwnView : OwnBase<Model[]> { }
					public class HiddenView : Library.HiddenBase<Model> { }
					public class Models : System.Collections.Generic.List<Model> { }
				}
				""", library);

			var found = new WpfProjectControlFinder().FindNew(project, [library]);

			Assert.Equal(["App.ModelView", "App.OwnView"], found.Select(control => control.FullName).Order(StringComparer.Ordinal));
			Assert.All(found, control => Assert.True(control.IsUserControl));
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	/// <summary>Components are looked for by their interfaces too, and an interface has no base. Whether reading beyond the table of types
	/// fails depends on the content of the assembly, here on nothing being before it.</summary>
	[Fact]
	public void AClassWithInterfaces_IsNoErrorForTheComponents()
	{
		var folder = Directory.CreateTempSubdirectory("wpf-toolbox").FullName;
		try
		{
			var project = Path.Combine(folder, "App.dll");
			Compile(project, """
				namespace App {
					public interface IPart { }
					public class Part : IPart { }
					public class Tool : System.ComponentModel.Component, IPart { }
				}
				""");
			var found = ICSharpCode.SharpDevelop.Designer.Remote.ToolboxMetadataDiscovery.Discover(project,
				[typeof(System.ComponentModel.Component).Assembly.Location, typeof(object).Assembly.Location],
				ICSharpCode.SharpDevelop.Designer.Remote.ToolboxMetadataDiscovery.ComponentBase, "", ICSharpCode.SharpDevelop.Designer.Remote.ToolboxMetadataDiscovery.ComponentInterface);
			Assert.Equal(["App.Tool"], found.Select(control => control.FullName));
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	/// <summary>As Visual Studio: a package with a manifest shows the controls that it lists, in the groups that it names. Its assembly may be
	/// named like one of the framework.</summary>
	[Fact]
	public void ThePackage_NamesTheGroupsOfItsControls()
	{
		var folder = Directory.CreateTempSubdirectory("wpf-toolbox").FullName;
		try
		{
			var project = Path.Combine(folder, "App.csproj");
			var package = Path.Combine(folder, "packages", "gauges", "1.0.0");
			Directory.CreateDirectory(Path.Combine(package, "tools"));
			Directory.CreateDirectory(Path.Combine(folder, "obj"));
			File.WriteAllText(Path.Combine(folder, "obj", "project.assets.json"), $$"""
				{ "libraries": { "Gauges/1.0.0": { "type": "package", "path": "gauges/1.0.0", "files": ["gauges.nuspec", "tools/VisualStudioToolsManifest.xml"] },
				    "Other/1.0.0": { "type": "package", "path": "other/1.0.0", "files": ["other.nuspec"] }, "Lib/1.0.0": { "type": "project", "path": "../Lib/Lib.csproj" } },
				  "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(folder, "packages"))}}: {} } }
				""");
			File.WriteAllText(Path.Combine(package, "tools", "VisualStudioToolsManifest.xml"), """
				<FileList>
				  <File Reference = "Microsoft.Gauges.v1.2.dll" >
				    <ToolboxItems UIFramework="WPF" VSCategory="Gauges &amp; Dials"><Item Type="Gauges.Round" /></ToolboxItems>
				    <ToolboxItems UIFramework="WPF" VSCategory="Small Gauges"><Item Type="Gauges.Small" /><Item Type="Gauges.Missing" /></ToolboxItems>
				    <ToolboxItems UIFramework="WinForms" VSCategory="Forms Gauges"><Item Type="Gauges.Part" /></ToolboxItems>
				  </File>
				  <File Reference="Plain.dll"><ToolboxItems UIFramework="WPF" BlendCategory="Only Blend"><Item Type="Plain.One" /></ToolboxItems></File>
				  <File Reference="Old.dll"><ToolboxItems UIFramework="WPF" VSCategory="Old"><Item Type="Old.Renamed" /></ToolboxItems></File>
				</FileList>
				""");
			string Library(string name, string source)
			{
				var path = Path.Combine(folder, name + ".dll");
				Compile(path, source.Replace("Control;", "System.Windows.Controls.Control { }"));
				return path;
			}
			string[] references = [
				Library("Microsoft.Gauges.v1.2", "namespace Gauges { public class Round : Control; [System.ComponentModel.ToolboxItem(false)] public class Small : Control; public class Part : Control; }"),
				Library("Microsoft.Unlisted", "namespace Unlisted { public class One : Control; }"),
				Library("Plain", "namespace Plain { public class One : Control; public class Two : Control; }"),
				Library("Old", "namespace Old { public class New : Control; }")];

			Assert.Equal([("Gauges.Round", "Gauges & Dials"), ("Gauges.Small", "Small Gauges"), ("Old.New", null), ("Plain.One", null), ("Plain.Two", null)],
				new WpfProjectControlFinder().FindNew("", references, project).Select(control => (control.FullName, control.PackageGroup)).OrderBy(found => found.FullName, StringComparer.Ordinal));

			// A manifest that cannot be read is as none.
			File.WriteAllText(Path.Combine(package, "tools", "VisualStudioToolsManifest.xml"), "<FileList><File");
			File.SetLastWriteTimeUtc(Path.Combine(folder, "obj", "project.assets.json"), DateTime.UtcNow.AddMinutes(1));
			Assert.Equal(["Old.New", "Plain.One", "Plain.Two"],
				new WpfProjectControlFinder().FindNew("", references, project).Select(control => control.FullName).Order(StringComparer.Ordinal));
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	[Fact]
	public void ControlsOfTheProjectAndItsReferences_AreFoundOnce()
	{
		var folder = Directory.CreateTempSubdirectory("wpf-toolbox").FullName;
		try
		{
			var library = Path.Combine(folder, "Library.dll");
			var project = Path.Combine(folder, "App.dll");
			Compile(library, "namespace Library { public class Gauge : System.Windows.Controls.Control { } }");
			Compile(project, """
				namespace App {
					public class Address : System.Windows.Controls.UserControl { }
					public class SmallGauge : Library.Gauge { }
					public class MainWindow : System.Windows.Window { }
					public class StartPage : System.Windows.Controls.Page { }
					public abstract class Base : System.Windows.Controls.UserControl { }
					public class NeedsText : System.Windows.Controls.UserControl { public NeedsText(string text) { } }
					[System.ComponentModel.ToolboxItem(false)] public class Hidden : System.Windows.Controls.UserControl { }
					class Internal : System.Windows.Controls.UserControl { }
					public class Model { }
				}
				""", library);
			var finder = new WpfProjectControlFinder();
			string[] references = [library, typeof(System.Windows.FrameworkElement).Assembly.Location, Path.Combine(folder, "Missing.dll")];

			var found = finder.FindNew(project, references);
			Assert.Equal(["App.Address", "App.SmallGauge", "Library.Gauge"], found.Select(control => control.FullName).Order(StringComparer.Ordinal));
			Assert.True(found.Single(control => control.Name == "Address").IsUserControl);
			Assert.Equal("clr-namespace:App;assembly=App", WpfToolbox.BuildToolboxItemInfo(found.Single(control => control.Name == "Address")).XamlNamespace);
			Assert.Empty(finder.FindNew(project, references));

			// After a build only what is new.
			Compile(project, "namespace App { public class Address : System.Windows.Controls.UserControl { } public class Added : System.Windows.Controls.UserControl { } }");
			File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddMinutes(1));
			Assert.Equal(["App.Added"], finder.FindNew(project, references).Select(control => control.FullName));
			// A project that is not built yet has none.
			Assert.Empty(new WpfProjectControlFinder().FindNew("", []));
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}
}
