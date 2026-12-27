using System;
using System.Collections.Generic;
using System.Drawing.Design;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.FormsDesigner;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.WpfDesign.AddIn;
using Microsoft.Build.Construction;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ProjectReferenceFrameworksTests
{
	[Theory]
	[InlineData("net11.0-windows", "net11.0-windows", true)]
	[InlineData("net11.0-windows", "net11.0", true)]
	[InlineData("net11.0-windows", "net10.0-windows7.0", true)]
	[InlineData("net11.0-windows", "netstandard2.0", true)]
	[InlineData("net48", "netstandard2.0", true)]
	[InlineData("net10.0-windows", "net11.0-windows", false)]
	[InlineData("net11.0", "net11.0-windows", false)]
	[InlineData("net11.0-windows", "net11.0-windows10.0.19041.0", false)]
	[InlineData("net11.0-windows", "net48", false)]
	[InlineData("net11.0-windows", "net48;net10.0", true)]
	[InlineData("net48;net11.0", "net10.0", false)]
	[InlineData("net11.0", "", false)]
	[InlineData("", "net11.0", false)]
	public void AReferenceFits_WhenEachFrameworkOfTheProjectCanUseOneOfTheOther(string project, string other, bool fits)
		=> Assert.Equal(fits, ProjectReferences.FrameworksFit(project, other));
}

/// <summary>The Toolbox of a form. In a child process: there is one Toolbox, which belongs to the thread that asks first.</summary>
public sealed class FormsToolboxScopesTests
{
	[Fact]
	public void Toolbox() => WpfTestChild.Run("-method", "*FormsToolboxScopesChildTests." + nameof(FormsToolboxScopesChildTests.AFormIsOfferedOnlyWhatItsProjectCanReferTo));
}

public sealed class FormsToolboxScopesChildTests
{
	readonly ISolution solution = System.Reflection.DispatchProxy.Create<ISolution, RestorePackagesCommandTests.Stub>();
	readonly SimpleModelCollection<IProject> projects = new();

	class TestProject : MSBuildBasedProject
	{
		public TestProject() : base((ProjectLoadInformation)null!) { }
		public List<ProjectItem> References = null!;
		public string Output = null!;
		public override IEnumerable<ProjectItem> GetItemsOfType(ItemType itemType) => References.Where(item => item.ItemType == itemType);
		public override string AssemblyName { get => Path.GetFileNameWithoutExtension(FileName.ToString()); set { } }
		public override FileName OutputAssemblyFullPath => FileName.Create(Output);
		public override bool IsReadOnly => false;
	}

	// Only what the search reads is set, with the project file in memory.
	TestProject Add(string folder, string name, string framework, params TestProject[] references)
	{
		var project = (TestProject)RuntimeHelpers.GetUninitializedObject(typeof(TestProject));
		void Set(Type type, string field, object value) => type.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(project, value);
		Set(typeof(AbstractProject), "parentSolution", solution);
		Set(typeof(AbstractProject), "syncRoot", new object());
		Set(typeof(AbstractProject), "fileName", FileName.Create(Path.Combine(folder, name, name + ".csproj")));
		Set(typeof(AbstractProject), "activeConfiguration", new ConfigurationAndPlatform("Debug", "AnyCPU"));
		var file = ProjectRootElement.Create();
		file.AddProperty("TargetFramework", framework);
		Set(typeof(MSBuildBasedProject), "projectFile", file);
		Set(typeof(MSBuildBasedProject), "currentlyOpenProject", new Microsoft.Build.Evaluation.Project(file));
		project.Output = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, name, "bin")).FullName, name + ".dll");
		File.WriteAllText(project.Output, "");
		project.References = references.Select(reference => (ProjectItem)new ProjectReferenceProjectItem(project, reference)).ToList();
		projects.Add(project);
		return project;
	}

	static void AddControl(string assembly, string type) => SharedToolbox.Instance.AddItems([new SharedToolboxItem(assembly + " Components", type, FormsToolboxScopes.Of(assembly),
		payload: new ToolboxItem { TypeName = type, DisplayName = type })]);

	[UIFact]
	public void AFormIsOfferedOnlyWhatItsProjectCanReferTo()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by FormsToolboxScopesTests in a fresh process.");
		if (Application.Current == null)
			_ = new Application();
		AddInTestSupport.InitializeServices();
		((RestorePackagesCommandTests.Stub)(object)solution).Values["get_Projects"] = projects;
		SD.Services.AddService(typeof(IToolboxService), FileChangeWatcherTests.Answering<IToolboxService>.Create((_, _) => null));
		var folder = Directory.CreateTempSubdirectory("forms-toolbox").FullName;
		try {
			var library = Add(folder, "Library", "net11.0-windows");
			var beside = Add(folder, "Beside", "net11.0-windows");
			var app = Add(folder, "App", "net11.0-windows", library);
			var newer = Add(folder, "Newer", "net12.0-windows");
			var user = Add(folder, "User", "net11.0-windows", app);
			Add(folder, "Plain", "net11.0-windows");
			foreach (var project in new[] { library, beside, app, newer, user })
				AddControl(project.AssemblyName, "Demo." + project.AssemblyName);
			// The copy of a project that was referred to once, and a package's assembly.
			File.WriteAllText(Path.Combine(Path.GetDirectoryName(app.Output)!, "Newer.dll"), "");
			File.WriteAllText(Path.Combine(Path.GetDirectoryName(app.Output)!, "Vendor.dll"), "");
			AddControl("Vendor", "Demo.Vendor");

			WpfToolbox.Instance.GetToolboxControl([], FormsToolboxScopes.For(app));
			Assert.Equal(["Demo.App", "Demo.Beside", "Demo.Library", "Demo.Vendor"],
				SharedToolbox.Instance.VisibleItems.Select(item => item.DisplayName).Where(name => name.StartsWith("Demo.")));
			Assert.Equal("App Components", SharedToolbox.Instance.VisibleItems.First().CategoryName);
			// A form of no project has only the controls of Windows Forms.
			Assert.Empty(FormsToolboxScopes.For(null));

			Assert.Same(beside, FormsToolboxScopes.MissingReference(app, "Demo.Beside"));
			foreach (var type in new[] { "Demo.App", "Demo.Library", "Demo.Vendor", "Demo.User", "Demo.Newer", "System.Windows.Forms.Button" })
				Assert.Null(FormsToolboxScopes.MissingReference(app, type));
			// Its own control comes before one of the same name beside it.
			AddControl("App", "Demo.Beside");
			Assert.Null(FormsToolboxScopes.MissingReference(app, "Demo.Beside"));

			// Before the next build the assembly is only where its own project has it.
			Assert.Equal([library.Output], FormsToolboxScopes.FilesToCome(app, [app.Output]));
			Assert.Empty(FormsToolboxScopes.FilesToCome(app, [app.Output, Path.Combine(folder, "Library.dll")]));
			Assert.True(ProjectReferences.ClosesCircle(library, user));
			Assert.False(ProjectReferences.ClosesCircle(user, library));
		} finally {
			Directory.Delete(folder, recursive: true);
		}
	}
}
