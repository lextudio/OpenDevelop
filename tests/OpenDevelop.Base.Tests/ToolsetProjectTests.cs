using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Whose tools build a project: a C++ project's also build every project that refers to it.</summary>
public sealed class ToolsetProjectTests
{
	readonly ISolution solution = DispatchProxy.Create<ISolution, RestorePackagesCommandTests.Stub>();
	readonly SimpleModelCollection<IProject> projects = new();

	public ToolsetProjectTests()
		=> ((RestorePackagesCommandTests.Stub)(object)solution).Values["get_Projects"] = projects;

	class PlainProject : MSBuildBasedProject
	{
		public PlainProject() : base((ProjectLoadInformation)null!) { }
		public List<ProjectItem> References = null!;
		public override IEnumerable<ProjectItem> GetItemsOfType(ItemType itemType) => itemType == ItemType.ProjectReference ? References : [];
	}

	sealed class CppProject : PlainProject
	{
		public override bool IsBuiltByDotNet => false;
	}

	// No MSBuild evaluation: only what the search reads is set.
	T Add<T>(string name, params IProject[] references) where T : PlainProject
	{
		var project = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
		void Set(string field, object value) => typeof(AbstractProject).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(project, value);
		Set("parentSolution", solution);
		Set("syncRoot", new object());
		Set("fileName", FileName.Create(Path.Combine(Path.GetTempPath(), "Toolset", name, name + ".proj")));
		project.References = references.Select(reference => (ProjectItem)new ProjectReferenceProjectItem(project, reference)).ToList();
		projects.Add(project);
		return project;
	}

	[Fact]
	public void WithoutACppProject_TheDotNetSdkBuildsAll()
	{
		var library = Add<PlainProject>("Library");
		Assert.Null(library.ToolsetProject);
		Assert.Null(Add<PlainProject>("App", library).ToolsetProject);
	}

	[Fact]
	public void OnlyWhatRefersToTheCppProject_UsesItsTools()
	{
		var other = Add<PlainProject>("Other");
		var cpp = Add<CppProject>("Cpp");
		var direct = Add<PlainProject>("Direct", other, cpp);
		var indirect = Add<PlainProject>("Indirect", direct);
		// A circle of references ends the search as well.
		other.References.Add(new ProjectReferenceProjectItem(other, other));

		Assert.Same(cpp, cpp.ToolsetProject);
		Assert.Same(cpp, direct.ToolsetProject);
		Assert.Same(cpp, indirect.ToolsetProject);
		Assert.Null(other.ToolsetProject);
	}
}
