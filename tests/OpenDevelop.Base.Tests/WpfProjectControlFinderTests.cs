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
