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
		public override ProjectItem CreateProjectItem(IProjectItemBackendStore item) => new FileProjectItem(this, item);
	}

	sealed class CppProject(ProjectLoadInformation information) : LoadedProject(information)
	{
		public override bool IsBuiltByDotNet => false;
	}

	internal static void With(bool isCpp, System.Action<ICustomTypeDescriptor, string> test, string properties = "")
	{
		var directory = Directory.CreateTempSubdirectory("od-file-properties");
		SD.InitializeForUnitTests();
		try {
			SD.Services.AddService(typeof(IMSBuildEngine), FileChangeWatcherTests.Answering<IMSBuildEngine>.Create((name, _) => name == "get_GlobalBuildProperties" ? new Dictionary<string, string>() : null));
			SD.Services.AddService(typeof(IMessageLoop), FileChangeWatcherTests.Answering<IMessageLoop>.Create((_, _) => null));
			SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((_, _) => null));
			string file = Path.Combine(directory.FullName, "App.proj");
			File.WriteAllText(Path.Combine(directory.FullName, "a.txt"), "");
			File.WriteAllText(file, "<Project>\n" + properties + "  <ItemGroup>\n    <AvailableItemName Include=\"Special\" />\n    <None Include=\"*.txt\" />\n  </ItemGroup>\n</Project>\n");
			using var collection = new ProjectCollection();
			var solution = FileChangeWatcherTests.Answering<IMSBuildSolution>.Create((name, _) => name == "get_MSBuildProjectCollection" ? collection : null);
			var information = new ProjectLoadInformation(solution, FileName.Create(file), "App") { ActiveProjectConfiguration = new ConfigurationAndPlatform("Debug", "AnyCPU") };
			using MSBuildBasedProject project = isCpp ? new CppProject(information) : new LoadedProject(information);
			// The rows as the pad gets them; the class is the shell's own.
			System.Type Shell(string name) => Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Services.ProjectBrowserNode" + name, throwOnError: true)!;
			object Make(string name, params object?[] values)
			{
				var constructor = Shell(name).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderByDescending(c => c.GetParameters().Length).First();
				return constructor.Invoke(constructor.GetParameters().Select((parameter, i) => i < values.Length ? values[i] : parameter.DefaultValue).ToArray());
			}
			var node = Make("Context", "a.txt", Path.Combine(directory.FullName, "a.txt"), false, System.Enum.Parse(Shell("Kind"), "File"));
			test((ICustomTypeDescriptor)Make("Properties", node, project), file);
		} finally {
			SD.TearDownForUnitTests();
			directory.Delete(true);
		}
	}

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
