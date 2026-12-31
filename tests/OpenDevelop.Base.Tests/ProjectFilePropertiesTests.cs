#nullable enable
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using ProjectCollection = Microsoft.Build.Evaluation.ProjectCollection;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Properties pad offers for a file of a project, and what a change writes into the project file.</summary>
[Collection(ProcessWideStateCollection.Name)]
public class ProjectFilePropertiesTests
{
	class LoadedProject(ProjectLoadInformation information) : MSBuildBasedProject(information)
	{
		public override ProjectItem CreateProjectItem(IProjectItemBackendStore item) => item.ItemType == ItemType.Reference ? new ReferenceProjectItem(this, item) : new FileProjectItem(this, item);
	}

	sealed class CppProject(ProjectLoadInformation information) : LoadedProject(information)
	{
		public override bool IsBuiltByDotNet => false;
	}

	internal static void With(bool isCpp, System.Action<ICustomTypeDescriptor, string> test, string properties = "")
		=> WithNode(isCpp, "File", "a.txt", "a.txt", test, properties);

	static void WithNode(bool isCpp, string kind, string name, string path, System.Action<ICustomTypeDescriptor, string> test, string properties = "")
		=> WithProject(isCpp, (project, file) => {
			// The rows as the pad gets them; the class is the shell's own.
			System.Type Shell(string name) => Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Services.ProjectBrowserNode" + name, throwOnError: true)!;
			object Make(string name, params object?[] values)
			{
				var constructor = Shell(name).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderByDescending(c => c.GetParameters().Length).First();
				return constructor.Invoke(constructor.GetParameters().Select((parameter, i) => i < values.Length ? values[i] : parameter.DefaultValue).ToArray());
			}
			var node = Make("Context", name, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, path)), false, System.Enum.Parse(Shell("Kind"), kind), null, null, null, kind == "File" ? null : path);
			test((ICustomTypeDescriptor)Make("Properties", node, project), file);
		}, properties);

	/// <summary>A Node project, for example: an editor's file is found in it, which makes it the current project.</summary>
	[Fact]
	public void TheFilesOfAProjectWithoutALanguageOfItsOwnAreFound()
		=> WithProject(isCpp: false, (loaded, file) => {
			var behavior = new DefaultProjectBehavior(loaded);
			var items = loaded.Items.Select(item => (item.ItemType.ItemName, behavior.CreateProjectItem(new Element(item)).GetType())).ToArray();
			Assert.Contains(("None", typeof(FileProjectItem)), items);
			Assert.Contains(("AvailableItemName", typeof(UnknownProjectItem)), items);
		}, "");

	sealed class Element(ProjectItem item) : IProjectItemBackendStore
	{
		public IProject Project => item.Project;
		public string UnevaluatedInclude { get => item.Include; set { } }
		public string EvaluatedInclude { get => item.Include; set { } }
		public ItemType ItemType { get => item.ItemType; set { } }
		public string GetEvaluatedMetadata(string name) => "";
		public string GetMetadata(string name) => "";
		public bool HasMetadata(string name) => false;
		public void RemoveMetadata(string name) { }
		public void SetEvaluatedMetadata(string name, string value) { }
		public void SetMetadata(string name, string value) { }
		public IEnumerable<string> MetadataNames => new string[0];
	}

	[Theory]
	[InlineData("App", "Sln", null, "App - IDE")]
	[InlineData(null, "Sln", null, "Sln - IDE")]
	[InlineData(null, null, "/home/me/site", "site - IDE")]
	[InlineData(null, null, null, "IDE")]
	public void TheTitleNamesWhatIsOpen(string? project, string? solution, string? folder, string title)
		=> Assert.Equal(title, Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Workbench.WpfWorkbench", throwOnError: true)!.GetMethod("GetTitle")!.Invoke(null, new object?[] { project, solution, folder, "IDE" }));

	sealed class ShellPropertyService(string directory) : PropertyServiceImpl
	{
		public override DirectoryName ConfigDirectory => DirectoryName.Create(directory);
	}

	/// <summary>Each write has a time of its own: two in quick succession can have the same one, since the clock of Windows moves every 15 ms.</summary>
	static void WriteLater(string path, string content, int minute)
	{
		File.WriteAllText(path, content);
		File.SetLastWriteTimeUtc(path, new System.DateTime(2026, 1, 1, 0, minute, 0, System.DateTimeKind.Utc));
	}

	static void WithProject(bool isCpp, System.Action<MSBuildBasedProject, string> test, string properties, string condition = "")
	{
		var directory = Directory.CreateTempSubdirectory("od-file-properties");
		SD.InitializeForUnitTests();
		SD.Services.RemoveService(typeof(IPropertyService));
		SD.Services.AddService(typeof(IPropertyService), new ShellPropertyService(directory.FullName));
		try {
			SD.Services.AddService(typeof(IMSBuildEngine), FileChangeWatcherTests.Answering<IMSBuildEngine>.Create((name, _) => name == "get_GlobalBuildProperties" ? new Dictionary<string, string>() : null));
			SD.Services.AddService(typeof(IMessageLoop), FileChangeWatcherTests.Answering<IMessageLoop>.Create((_, _) => null));
			SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((_, _) => null));
			string file = Path.Combine(directory.FullName, "App.proj");
			File.WriteAllText(Path.Combine(directory.FullName, "a.txt"), "");
			File.WriteAllText(file, "<Project>\n" + properties + "  <ItemGroup>\n    <AvailableItemName Include=\"Special\" />\n    <None Include=\"*.txt\"" + condition + " />\n  </ItemGroup>\n</Project>\n");
			using var collection = new ProjectCollection();
			var solution = FileChangeWatcherTests.Answering<IMSBuildSolution>.Create((name, _) => name == "get_MSBuildProjectCollection" ? collection : null);
			var information = new ProjectLoadInformation(solution, FileName.Create(file), "App") { ActiveProjectConfiguration = new ConfigurationAndPlatform("Debug", "AnyCPU") };
			using MSBuildBasedProject project = isCpp ? new CppProject(information) : new LoadedProject(information);
			test(project, file);
		} finally {
			SD.TearDownForUnitTests();
			directory.Delete(true);
		}
	}

	[Fact]
	public void TheHeadOfThePadShowsTheNameAndNoClassOfTheIde()
		=> With(false, (properties, _) => {
			var converter = new Xceed.Wpf.Toolkit.PropertyGrid.Converters.SelectedObjectConverter();
			string? Head(string part) => (string?)converter.Convert(properties, typeof(string), part, System.Globalization.CultureInfo.InvariantCulture);
			Assert.Equal(("a.txt", ""), PropertyPadLook.HeadOf(Head("SelectedObjectName"), Head("TypeName")));
		});

	static string[] Rows(ICustomTypeDescriptor properties) => properties.GetProperties().Cast<PropertyDescriptor>()
		.Where(row => row.Name is "ItemType" or "BuildAction" or "CopyToOutputDirectory" or "CustomTool" or "CustomToolNamespace").Select(row => row.Name + (row.IsReadOnly ? " (read only)" : "")).Order().ToArray();

	sealed class Context(object instance, PropertyDescriptor property) : ITypeDescriptorContext
	{
		public IContainer? Container => null;
		public object Instance => instance;
		public PropertyDescriptor PropertyDescriptor => property;
		public object? GetService(System.Type serviceType) => null;
		public void OnComponentChanged() { }
		public bool OnComponentChanging() => true;
	}

	internal static string[] Values(ICustomTypeDescriptor properties, string row)
	{
		var property = properties.GetProperties()[row]!;
		return property.Converter.GetStandardValues(new Context(properties, property))!.Cast<string>().ToArray();
	}

	const string References = """
		  <ItemGroup>
		    <PackageReference Include="Newtonsoft.Json" Version="13.0.4" />
		    <PackageReference Include="Central.Package" />
		    <ProjectReference Include="..\Lib\Lib.csproj" />
		    <Reference Include="Named, Version=1.2.3.0, Culture=neutral"><HintPath>libs\Named.dll</HintPath><Private>false</Private></Reference>
		    <Reference Include="System.Xml" />
		  </ItemGroup>

		""";

	/// <summary>The path of a package node is one of its files, which the project file does not name.</summary>
	[Theory]
	[InlineData("PackageReference", "Newtonsoft.Json (13.0.4)", "../../packages/newtonsoft.json/13.0.4", "PackageReference", "Newtonsoft.Json", "13.0.4", "")]
	[InlineData("PackageReference", "Central.Package (2.1.0-beta)", "../../packages/central.package/2.1.0-beta", "PackageReference", "Central.Package", "2.1.0-beta", "")]
	[InlineData("PackageReference", "Transitive (3.0.0)", "../../packages/transitive/3.0.0", "", "Transitive", "3.0.0", "")]
	[InlineData("ProjectReference", "Lib", "../Lib/Lib.csproj", "ProjectReference", "../Lib/Lib.csproj", "", "")]
	[InlineData("Reference", "Named", "libs/Named.dll", "Reference", "Named, Version=1.2.3.0, Culture=neutral", "1.2.3.0", "false")]
	[InlineData("Reference", "System.Xml", "System.Xml", "Reference", "System.Xml", "", "")]
	public void AReferenceShowsItsItem(string kind, string name, string path, string itemType, string include, string version, string isPrivate) => WithNode(isCpp: false, kind, name, path, (properties, _) => {
		string Value(string row) => (string)properties.GetProperties()[row]!.GetValue(properties)!;
		Assert.Equal((itemType, include, version, isPrivate), (Value("ItemType"), Value("Include").Replace('\\', '/'), Value("Version"), Value("Private")));
	}, References);

	/// <summary>From the evaluated project to the row: the caption of the node in the Projects pad has the version, and the Properties pad shows it.</summary>
	[Theory]
	[InlineData("Central.Package", "2.1.0-beta")]
	[InlineData("central.range", "[1.0,2.0)")]
	[InlineData("Overridden", "3.0.0")]
	[InlineData("Own", "4.0.0")]
	[InlineData("None", "")]
	public void AVersionOfDirectoryPackagesPropsIsShown(string id, string version) => WithProject(isCpp: false, (project, file) => {
		const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		System.Type Shell(string name) => Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Services." + name, throwOnError: true)!;
		File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "Directory.Packages.props"), """
			<Project>
			  <ItemGroup>
			    <PackageVersion Include="Central.Package" Version="2.1.0-beta" />
			    <PackageVersion Include="Central.Range" Version="[1.0,2.0)" />
			    <PackageVersion Include="Overridden" Version="2.0.0" />
			  </ItemGroup>
			</Project>
			""");
		project.PerformUpdateOnProjectFile(() => { }); // evaluates it again

		// A project with an Sdk goes through the evaluated items, any other through the items of the project.
		var items = (IEnumerable<EvaluatedProjectItem>)Shell("ProjectDisplayItems").GetMethod("GetEvaluatedDependencyItems", all)!.Invoke(null, [project])!;
		Assert.Equal(version, items.Single(item => item.EvaluatedInclude == id).GetMetadata("Version"));

		var provider = System.Activator.CreateInstance(Shell("SharpDevelopProjectTreeProvider"), project, false)!;
		var tree = (Microsoft.VisualStudio.ProjectSystem.IProjectTree)provider.GetType().GetMethod("BuildTree")!.Invoke(provider, null)!;
		IEnumerable<Microsoft.VisualStudio.ProjectSystem.IProjectTree> All(Microsoft.VisualStudio.ProjectSystem.IProjectTree node) => node.Children.SelectMany(All).Prepend(node);
		var package = Assert.Single(All(tree), node => node.Flags.Contains(Microsoft.VisualStudio.ProjectSystem.ProjectTreeFlags.Common.PackageReference) && node.Caption.Split(' ')[0] == id);
		Assert.Equal(version == "" ? id : id + " (" + version + ")", package.Caption);

		var model = Shell("ProjectBrowserTreeBuilder").GetMethod("ConvertProjectTreeNode", all)!.Invoke(null, [package, file, false])!;
		var node = model.GetType().GetMethod("ToContext", all)!.Invoke(model, null)!;
		var properties = (ICustomTypeDescriptor)Shell("ProjectBrowserNodeProperties").GetConstructors(all).Single(c => c.GetParameters().Length == 2).Invoke([node, project]);
		Assert.Equal((id, version), (properties.GetProperties()["Include"]!.GetValue(properties), properties.GetProperties()["Version"]!.GetValue(properties)));
	}, """
		  <Import Project="Directory.Packages.props" Condition="Exists('Directory.Packages.props')" />
		  <ItemGroup>
		    <PackageReference Include="Central.Package" />
		    <PackageReference Include="central.range" />
		    <PackageReference Include="Overridden" VersionOverride="3.0.0" />
		    <PackageReference Include="Own" Version="4.0.0" />
		    <PackageReference Include="None" />
		  </ItemGroup>

		""");

	/// <summary>MSBuild keeps the imported file in memory: without reading it again the old version stayed until the IDE was restarted.</summary>
	[Fact]
	public void AChangedCentralVersionIsSeenAtOnce() => WithProject(isCpp: false, (project, file) => {
		int minute = 0;
		string central = Path.Combine(Path.GetDirectoryName(file)!, "Directory.Packages.props");
		string Content(string version) => $"""
			<Project>
			  <ItemGroup>
			    <PackageVersion Include="Central" Version="{version}" />
			    <PackageVersion Include="OneFramework" Version="{version}" />
			  </ItemGroup>
			</Project>
			""";
		void Write(string version) => WriteLater(central, Content(version), ++minute);
		Write("1.0.0");
		project.PerformUpdateOnProjectFile(() => { });
		string Evaluated() => project.GetEvaluatedProjectItems().Single(item => item.ItemType == "PackageVersion" && item.EvaluatedInclude == "Central").GetMetadata("Version");
		Assert.Equal("1.0.0", Evaluated());
		Assert.Equal("1.0.0", ICSharpCode.PackageManagement.SolutionPackages.CollectAll(project)["OneFramework"]);

		ICSharpCode.SharpDevelop.NuGet.ProjectPackageReferences.AddOrUpdate(project, "Central", "2.0.0");
		Assert.Contains("Include=\"Central\" Version=\"2.0.0\"", File.ReadAllText(central));
		Assert.Equal("2.0.0", Evaluated());

		Write("3.0.0"); // by an editor or git
		Assert.Equal("3.0.0", Evaluated());
		var import = Microsoft.Build.Construction.ProjectRootElement.TryOpen(central, project.MSBuildProjectCollection)!;
		int read = import.Version;
		Assert.Equal("3.0.0", Evaluated());
		Assert.Equal(read, import.Version); // unchanged: not read once more

		Write("4.0.0"); // a change that is taken back
		project.ReloadFromDisk();
		Assert.Equal("4.0.0", Evaluated());
		Assert.Equal("4.0.0", ICSharpCode.PackageManagement.SolutionPackages.CollectAll(project)["OneFramework"]);
	}, """
		  <PropertyGroup>
		    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
		    <DirectoryPackagesPropsPath>$(MSBuildProjectDirectory)/Directory.Packages.props</DirectoryPackagesPropsPath>
		  </PropertyGroup>
		  <Import Project="Directory.Packages.props" Condition="Exists('Directory.Packages.props')" />
		  <ItemGroup>
		    <PackageReference Include="Central" />
		    <PackageReference Include="OneFramework" Condition="'$(TargetFramework)' == 'net10.0'" />
		  </ItemGroup>

		""");

	/// <summary>Each change of an import is reported once, with a file that appears or goes; without a change nothing is evaluated.</summary>
	[Fact]
	public void AProjectWithAChangedImportIsFoundOnce() => WithProject(isCpp: false, (project, file) => {
		string directory = Path.GetDirectoryName(file)!, import = Path.Combine(directory, "my.targets"), props = Path.Combine(directory, "Directory.Build.props");
		void Write(string path, int minute)
		{
			File.WriteAllText(path, "<Project />");
			File.SetLastWriteTimeUtc(path, new System.DateTime(2026, 1, 1, 0, minute, 0, System.DateTimeKind.Utc));
		}
		Write(import, 1);
		var changes = new ImportedFileChanges();
		int Found() => changes.Take([project]).Count;
		project.PerformUpdateOnProjectFile(() => { });
		_ = project.GetEvaluatedProperty("Any");
		Assert.Equal(0, Found());
		Assert.True(changes.Has(import) && changes.Has(props));
		Assert.False(changes.Has(file) || changes.Has(Path.Combine(directory, "obj", "generated.props")));

		Write(import, 2);
		Assert.Equal([1, 0], [Found(), Found()]);
		Write(props, 1);
		Assert.Equal([1, 0], [Found(), Found()]);
		project.ReloadFromDisk();
		_ = project.GetEvaluatedProperty("Any");
		Assert.Equal(0, Found());
		Write(props, 2);
		project.ReloadFromDisk(); // as a restore does it
		_ = project.GetEvaluatedProperty("Any");
		changes.Reloaded(project);
		Assert.Equal(0, Found());
		File.Delete(props);
		Assert.Equal([1, 0], [Found(), Found()]);
	}, """
		  <PropertyGroup>
		    <MSBuildProjectExtensionsPath>$(MSBuildProjectDirectory)/obj/</MSBuildProjectExtensionsPath>
		  </PropertyGroup>
		  <Import Project="my.targets" Condition="Exists('my.targets')" />
		  <Import Project="Directory.Build.props" Condition="Exists('Directory.Build.props')" />

		""");

	/// <summary>Directory.Build.props and the like, changed by an editor or git: the way of a changed project file reads them again too.</summary>
	[Fact]
	public void AChangedImportIsReadWithTheProject() => WithProject(isCpp: false, (project, file) => {
		string import = Path.Combine(Path.GetDirectoryName(file)!, "Directory.Build.props");
		int minute = 0;
		void Write(string value) => WriteLater(import, "<Project><PropertyGroup><Shared>" + value + "</Shared></PropertyGroup></Project>", ++minute);
		Write("one");
		project.PerformUpdateOnProjectFile(() => { });
		Assert.Equal("one", project.GetEvaluatedProperty("Shared"));

		Write("other");
		project.ReloadFromDisk();
		Assert.Equal("other", project.GetEvaluatedProperty("Shared"));

		File.Delete(import);
		project.ReloadFromDisk();
		Assert.True(string.IsNullOrEmpty(project.GetEvaluatedProperty("Shared")));
	}, """
		  <Import Project="Directory.Build.props" Condition="Exists('Directory.Build.props')" />

		""");

	[Theory]
	[InlineData("File", "a.txt", new[] { "Extension", "LastModified", "ReadOnly", "Size" })]
	[InlineData("SolutionItem", "a.txt", new[] { "Extension", "LastModified", "ReadOnly", "Size" })]
	[InlineData("Solution", "App.proj", new[] { "Extension", "LastModified", "ReadOnly", "Size" })]
	[InlineData("Project", "App.proj", new[] { "Extension", "LastModified", "ReadOnly", "Size" })]
	[InlineData("Folder", ".", new[] { "LastModified" })]
	[InlineData("PackageReference", "Newtonsoft.Json (13.0.4)", new[] { "HintPath", "Private", "Version" })]
	[InlineData("DependenciesFolder", "Dependencies", new string[0])]
	public void OnlyTheRowsOfTheNodeAreShown(string kind, string name, string[] rows) => WithNode(isCpp: false, kind, name, name, (properties, _) =>
		Assert.Equal(rows, properties.GetProperties().Cast<PropertyDescriptor>().Where(row => row.Category is "File" or "Reference").Select(row => row.Name).Order()), References);

	[Fact]
	public void TheProjectNodeShowsItsFile() => WithNode(isCpp: false, "Project", "App", "App.proj", (properties, file) => {
		object? Value(string row) => properties.GetProperties()[row]!.GetValue(properties);
		Assert.Equal((".proj", new FileInfo(file).Length, false), (Value("Extension"), Value("Size"), Value("ReadOnly")));
		Assert.NotEqual("", Value("LastModified"));
	});

	/// <summary>The name and the category of a row, which the pad, DevFlow and the tests look for, are the same in every language; what the
	/// user reads comes from the resources.</summary>
	[Theory]
	[InlineData("File", "FullPath")]
	[InlineData("PackageReference", "Private")]
	public void TheTextsOfEveryRowAreTranslated(string kind, string shown) => WithNode(isCpp: false, kind, "a.txt", "a.txt", (properties, _) => {
		SD.Services.RemoveService(typeof(IResourceService));
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) => name == "GetString" ? "key:" + arguments[0] : null));
		var texts = System.Xml.Linq.XDocument.Load(TranslatedFiles.OfTheIde("StringResources.resx")).Root!.Elements("data").Select(data => "key:" + data.Attribute("name")!.Value).ToHashSet();
		var rows = properties.GetProperties().Cast<PropertyDescriptor>().ToArray();
		Assert.Contains(rows, row => row.Name == shown);
		Assert.All(rows, row => {
			Assert.Contains(row.DisplayName, texts);
			Assert.Contains(row.Description, texts);
			Assert.Contains(row.Category, ICSharpCode.SharpDevelop.Designer.Presentation.DesignerText.CategoryWords);
		});
	});

	[Fact]
	public void TheRowsOfAFileWriteTheProjectFileAndTakeItBack() => With(isCpp: false, (properties, file) => {
		string before = File.ReadAllText(file);
		void Set(string row, string value) => properties.GetProperties()[row]!.SetValue(properties, value);

		Assert.Equal(["BuildAction", "CopyToOutputDirectory", "CustomTool"], Rows(properties));
		Assert.Contains("Special", Values(properties, "BuildAction"));
		Assert.Contains("EmbeddedResource", Values(properties, "BuildAction"));
		Assert.Equal(["Never", "Always", "PreserveNewest"], Values(properties, "CopyToOutputDirectory"));

		Set("BuildAction", "Special");
		Assert.Equal("Special", properties.GetProperties()["BuildAction"]!.GetValue(properties));
		Assert.Contains("<Special Include=\"a.txt\" />", File.ReadAllText(file));
		Set("CopyToOutputDirectory", "PreserveNewest");
		Assert.Contains("<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>", File.ReadAllText(file));
		Set("CustomTool", "SomeTool");
		Assert.Contains("<Generator>SomeTool</Generator>", File.ReadAllText(file));
		Assert.Contains("CustomToolNamespace", Rows(properties));

		Set("CustomTool", "");
		Set("CopyToOutputDirectory", "Never");
		Set("BuildAction", "None");
		Assert.Equal(before, File.ReadAllText(file));
	});

	// The .NET SDK includes the files of the directory only where TargetFramework is set, so not where a project names several.
	[Fact]
	public void AProjectForSeveralFrameworksHasTheFilesOfTheActiveOne() => WithProject(isCpp: false, (project, file) => {
		FileName Name(string name) => FileName.Create(Path.Combine(Path.GetDirectoryName(file)!, name));
		void Activate(string framework) // as SetActiveTargetFramework, without saving to the shell
		{
			project.Preferences.Set("ActiveTargetFramework", framework);
			project.ClearFindFileCache();
		}
		Assert.Empty(project.GetItemsOfType(ItemType.None));
		var item = project.FindFile(Name("a.txt"));
		Assert.Equal(ItemType.None, item.ItemType);
		Assert.False(project.IsFileInProject(Name("b.txt")));
		Assert.True(project.AreWildcardItemsOutOfDate()); // nothing to compare with yet
		Assert.False(project.AreWildcardItemsOutOfDate());

		// It is included by another framework only.
		var other = project.FindFile(Name("Special.cs"));
		Assert.Equal(ItemType.Compile, other.ItemType);
		Assert.Same(item, project.FindFile(Name("a.txt"))); // the project is not evaluated again and again
		Assert.Same(other, project.FindFile(Name("Special.cs")));
		Assert.Equal([item, other], project.GetItemsOfAllFrameworks().OfType<FileProjectItem>().Where(file => file.ItemType.ItemName != "AvailableItemName"));
		Activate("net11.0");
		Assert.Equal(ItemType.Compile, project.FindFile(Name("Special.cs")).ItemType);
		Assert.NotNull(project.FindFile(Name("a.txt"))); // of net10.0 only
		Activate("net10.0");

		File.WriteAllText(Name("b.txt"), "");
		Assert.True(project.AreWildcardItemsOutOfDate());
		project.CreateItemsListFromMSBuild();
		Assert.True(project.IsFileInProject(Name("b.txt")));
		Assert.False(project.AreWildcardItemsOutOfDate());

		string before = File.ReadAllText(file);
		project.SetItemType(project.FindFile(Name("b.txt")), ItemType.Content);
		project.Save();
		Assert.Equal(before.Replace("</Project>", "  <ItemGroup>\n    <Content Include=\"b.txt\" />\n    <None Remove=\"b.txt\" />\n  </ItemGroup>\n</Project>"), File.ReadAllText(file).ReplaceLineEndings("\n"));
		Assert.Equal(ItemType.Content, project.FindFile(Name("b.txt")).ItemType);

		project.Items.Remove(project.FindFile(Name("a.txt")));
		project.Save();
		Assert.Contains("<None Remove=\"a.txt\" />", File.ReadAllText(file));
		Assert.False(project.IsFileInProject(Name("a.txt")));
	}, "  <PropertyGroup>\n    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>\n  </PropertyGroup>\n  <ItemGroup>\n    <Compile Include=\"Special.cs\" Condition=\"'$(TargetFramework)' == 'net11.0'\" />\n  </ItemGroup>\n", " Condition=\"'$(TargetFramework)' == 'net10.0'\"");

	[Fact]
	public void AFileOfACppProjectStaysAsItWas()
		=> With(isCpp: true, (properties, _) => Assert.Equal(["ItemType (read only)"], Rows(properties)));

	[Fact]
	public void AWpfProjectOffersTheBuildActionsOfWpf()
	{
		string[] ofWpf = ["ApplicationDefinition", "Page", "Resource"];
		With(isCpp: false, (properties, _) => Assert.Empty(Values(properties, "BuildAction").Intersect(ofWpf)));
		With(isCpp: false, (properties, _) => Assert.Equal(ofWpf, Values(properties, "BuildAction").Intersect(ofWpf)),
			"  <PropertyGroup>\n    <UseWPF>true</UseWPF>\n  </PropertyGroup>\n");
	}

	[Fact]
	public void ARowShowsTheRealValueWhenTheProjectFileIsReadOnly()
		=> WpfTestChild.Run("-method", "*ProjectFilePropertiesChildTests.ARowShowsTheRealValueWhenTheProjectFileIsReadOnly");
}

public class ProjectFilePropertiesChildTests
{
	[UIFact]
	public void ARowShowsTheRealValueWhenTheProjectFileIsReadOnly()
	{
		if (System.Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by ProjectFilePropertiesTests in a fresh process.");
		ProjectFilePropertiesTests.With(isCpp: false, (properties, file) => {
			var grid = new Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid { AutoGenerateProperties = true, SelectedObject = properties };
			int messages = 0;
			SD.Services.AddService(typeof(IPropertyPadHost), FileChangeWatcherTests.Answering<IPropertyPadHost>.Create((name, _) => name == "get_Grid" ? grid : null));
			SD.Services.RemoveService(typeof(IMessageService));
			SD.Services.AddService(typeof(IMessageService), FileChangeWatcherTests.Answering<IMessageService>.Create((_, _) => { messages++; return null; }));
			var row = grid.Properties.Cast<Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem>().Single(item => item.PropertyDescriptor.Name == "BuildAction");
			Assert.Equal("None", row.Value);

			string before = File.ReadAllText(file);
			File.SetAttributes(file, FileAttributes.ReadOnly);
			row.Value = "Special";
			grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
			File.SetAttributes(file, FileAttributes.Normal);

			Assert.Equal(1, messages);
			Assert.Equal("None", row.Value);
			Assert.Equal(before, File.ReadAllText(file));
		});
	}
}
