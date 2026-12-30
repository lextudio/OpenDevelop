using Hornung.ResourceToolkit;
using Hornung.ResourceToolkit.Refactoring;
using Hornung.ResourceToolkit.Resolver;
using Hornung.ResourceToolkit.ResourceFileContent;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class ResourceToolkitTests : IDisposable
{
	const string Resources = """
		<?xml version="1.0" encoding="utf-8"?>
		<root>
		  <!-- KEEP ME -->
		  <resheader name="reader">
		    <value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
		  </resheader>
		  <data name="Hello" xml:space="preserve">
		    <value>Hello!</value>
		    <comment>Shown at the start</comment>
		  </data>
		  <data name="Logo" type="System.Resources.ResXFileRef, System.Windows.Forms">
		    <value>pictures\gone.png;System.Drawing.Bitmap, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a</value>
		  </data>
		  <data name="Own" type="Demo.Money, Demo">
		    <value>12 EUR</value>
		  </data>
		  <metadata name="$this.Localizable" type="System.Boolean, mscorlib">
		    <value>True</value>
		  </metadata>
		</root>

		""";

	readonly string directory = Directory.CreateTempSubdirectory("od-restoolkit-").FullName;
	IProject? project;

	public ResourceToolkitTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((name, _) => name == "get_CurrentProject" ? project : null));
		SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((name, args) =>
			name == nameof(IFileService.GetFileContent) ? new StringTextSource(File.ReadAllText(args![0]!.ToString()!)) : null));
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(directory, true);
	}

	void OpenProject(params (ItemType Type, string Name)[] files)
	{
		var items = new SimpleModelCollection<ProjectItem>();
		project = FileChangeWatcherTests.Answering<IProject>.Create((name, _) => name switch {
			"get_Items" => items,
			"get_RootNamespace" => "Demo",
			"get_SyncRoot" => items,
			"get_Directory" => DirectoryName.Create(directory),
			_ => null,
		});
		foreach (var file in files)
			items.Add(new FileProjectItem(project, file.Type, file.Name));
	}

	string Write(string name, string text)
	{
		string path = Path.Combine(directory, name);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	/// <summary>The resource at the mark | of the code.</summary>
	ResourceResolveResult? Resolve(string code, string fileName = "Main.cs")
	{
		int offset = code.IndexOf('|');
		code = code.Remove(offset, 1);
		return ResourceResolverService.Resolve(Write(fileName, code), code, offset, null);
	}

	[Theory]
	[InlineData("class A { void B() { var mgr = new System.Resources.ResourceManager(\"Demo.Strings\", null); mgr.GetString(\"He|llo\"); } }")]
	[InlineData("class A { void B() { System.Resources.ResourceManager mgr; mgr = new System.Resources.ResourceManager(\"Demo.Strings\", null); mgr.GetString(\"He|llo\"); } }")]
	[InlineData("class A { static readonly ResourceManager mgr = new(\"Demo.Strings\", null); string B() => A.mgr?.GetString(\"He|llo\")!; }")]
	[InlineData("class A { ResourceManager mgr; A() { this.mgr = new ResourceManager(\"Demo.Strings\", null); } string B() => this.mgr.GetString(\"He|llo\"); }")]
	[InlineData("class A { ResourceManager f = new ResourceManager(\"Demo.Strings\", null); ResourceManager P => f; string B() => P.GetString(\"He|llo\"); }")]
	[InlineData("namespace Demo { class Strings { } class A { string B() => new ResourceManager(typeof(Strings)).GetString(\"He|llo\"); } }")]
	[InlineData("using RM = System.Resources.ResourceManager; class A { string B() { var mgr = new RM(\"Demo.Strings\", null); return mgr.GetString(\"He|llo\"); } }")]
	[InlineData("class Own : ResourceManager { } class A { string B() { var mgr = new Own(\"Demo.Strings\"); return mgr[\"He|llo\"]; } }")]
	public void The_Resource_Of_A_ResourceManager_Is_Found(string code)
	{
		string resources = Write("Strings.resx", Resources);
		var result = Resolve(code);
		Assert.NotNull(result);
		Assert.Equal("Hello", result.Key);
		Assert.Equal(resources, result.FileName);
		Assert.Equal("Hello", code.Replace("|", "").Substring(result.KeySpan!.Value.Start, result.KeySpan.Value.Length));
	}

	[Theory]
	[InlineData("class A { string B(Other mgr) => mgr.GetString(\"He|llo\"); }")]
	[InlineData("class A { ResourceManager mgr = new(\"Demo.Strings\", null); string B(Other mgr) => mgr.GetString(\"He|llo\"); }")]
	[InlineData("class A { Other mgr = new Other(\"Demo.Strings\"); string B() => mgr.GetString(\"He|llo\"); }")]
	[InlineData("class A { ResourceManager mgr = new(\"Demo.Strings\", null); string B() => mgr.GetString(name, \"He|llo\"); }")]
	[InlineData("class A { ResourceManager mgr = new(\"Strings.Other\", null); string B() => mgr.GetString(\"He|llo\"); }")]
	public void Other_Strings_Are_No_Resources(string code)
	{
		Write("Strings.resx", Resources);
		Assert.Null(Resolve(code)?.ResourceFileContent);
	}

	[Fact]
	public void The_Class_Of_A_Resource_File_Is_Found_In_Its_Own_File()
	{
		string resources = Write("Properties/Resources.resx", Resources);
		Write("Properties/Resources.Designer.cs", """
			namespace Demo.Properties {
				internal class Resources {
					private static global::System.Resources.ResourceManager resourceMan;
					internal static global::System.Resources.ResourceManager ResourceManager {
						get {
							if (object.ReferenceEquals(resourceMan, null)) {
								global::System.Resources.ResourceManager temp = new global::System.Resources.ResourceManager("Demo.Properties.Resources", typeof(Resources).Assembly);
								resourceMan = temp;
							}
							return resourceMan;
						}
					}
				}
			}
			""");
		OpenProject((ItemType.Compile, "Properties/Resources.Designer.cs"), (ItemType.EmbeddedResource, "Properties/Resources.resx"));

		var result = Resolve("class A { string B() => Properties.Resources.ResourceManager.GetString(\"He|llo\"); }", "Sub/Main.cs");
		Assert.Equal(Path.GetFullPath(resources), result?.FileName);
	}

	[Fact]
	public void A_Change_Leaves_The_Rest_Of_The_File_As_It_Is()
	{
		string path = Write("Strings.resx", Resources);
		// Those of this source file, which a checkout on Windows can change.
		string newLine = Resources.Contains("\r\n") ? "\r\n" : "\n";
		var content = new ResXResourceFileContent(path);

		content.SetValue("Hello", "Good morning");
		Assert.Equal(Resources.Replace("Hello!", "Good morning"), File.ReadAllText(path));
		content.SetValue("Hello", "Hello!");
		content.RenameKey("Hello", "Greeting");
		Assert.Equal(Resources.Replace("\"Hello\"", "\"Greeting\""), File.ReadAllText(path));
		content.RenameKey("Greeting", "Hello");
		content.Add("New", "a < b");
		string added = File.ReadAllText(path);
		Assert.Contains("<value>a &lt; b</value>", added);
		Assert.Equal(Resources, added.Replace("  <data name=\"New\" xml:space=\"preserve\">\n    <value>a &lt; b</value>\n  </data>\n".Replace("\n", newLine), ""));
		content.RemoveKey("New");
		Assert.Equal(Resources, File.ReadAllText(path));
	}

	[Fact]
	public void Entries_That_Cannot_Be_Loaded_Are_Shown_By_Their_Type()
	{
		var content = new ResXResourceFileContent(Write("Strings.resx", Resources));
		Assert.Equal(new[] { "Hello", "Logo", "Own" }, content.Data.Select(entry => entry.Key));
		Assert.True(content.TryGetValue("Own", out object own));
		Assert.Equal("Demo.Money, Demo", Assert.IsType<ResXValue>(own).Type);
	}

	[Fact]
	public void Every_Reference_Is_Found_Once()
	{
		string path = Write("Strings.resx", Resources);
		string code = "class A { ResourceManager m = new(\"Demo.Strings\", null); string B() => m.GetString(\"Hello\") + \"Hello\" + m.GetString(\"Gone\") + m.GetString(\"Hello\"); }";
		string source = Write("Main.cs", code);
		OpenProject((ItemType.Compile, "Main.cs"));

		var found = ResourceRefactoringService.FindReferences(new SpecificResourceReferenceFinder(path, "Hello"), null, SearchScope.CurrentProject);
		Assert.Equal(new[] { code.IndexOf("(\"Hello") + 2, code.LastIndexOf("(\"Hello") + 2 }, found.Select(reference => reference.Offset));
		Assert.All(found, reference => Assert.Equal(source, reference.FileName));
		var missing = ResourceRefactoringService.FindReferencesToMissingKeys(null, SearchScope.CurrentProject);
		Assert.Equal("Gone", Assert.Single(missing).Expression);
	}
}
