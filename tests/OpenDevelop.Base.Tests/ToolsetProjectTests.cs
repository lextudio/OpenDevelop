using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Converter;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Whose tools build a project: a C++ project's also build every project that refers to it.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ToolsetProjectTests : IDisposable
{
	readonly ISolution solution = DispatchProxy.Create<ISolution, RestorePackagesCommandTests.Stub>();
	readonly SimpleModelCollection<IProject> projects = new();

	public ToolsetProjectTests()
	{
		((RestorePackagesCommandTests.Stub)(object)solution).Values["get_Projects"] = projects;
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IMSBuildEngine), DispatchProxy.Create<IMSBuildEngine, Engine>());
	}

	public void Dispose() => SD.TearDownForUnitTests();

	/// <summary>The engine of the .NET SDK, which only notes what it is asked to build.</summary>
	public class Engine : DispatchProxy
	{
		public List<object?[]> Builds { get; } = new();

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			Assert.Equal(nameof(IMSBuildEngine.BuildAsync), method!.Name);
			Builds.Add(args!);
			return Task.FromResult(true);
		}
	}

	class PlainProject : MSBuildBasedProject
	{
		public PlainProject() : base((ProjectLoadInformation)null!) { }
		public List<ProjectItem> References = null!;
		public override IEnumerable<ProjectItem> GetItemsOfType(ItemType itemType) => itemType == ItemType.ProjectReference ? References : [];
	}

	sealed class CppProject : PlainProject
	{
		public List<IProject> Built = null!;
		public override bool IsBuiltByDotNet => false;

		protected internal override Task<bool> BuildProjectAsync(MSBuildBasedProject project, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, IProgressMonitor progressMonitor)
		{
			(Built ??= new()).Add(project);
			return Task.FromResult(true);
		}
	}

	class UpgradableProject : PlainProject, IUpgradableProject
	{
		public bool UpgradeDesired => true;
		public CompilerVersion CurrentCompilerVersion => CompilerVersion.MSBuild20;
		public TargetFramework CurrentTargetFramework => null!;
		public IEnumerable<CompilerVersion> GetAvailableCompilerVersions() => [];
		public IEnumerable<TargetFramework> GetAvailableTargetFrameworks() => [];
		public void UpgradeProject(CompilerVersion newVersion, TargetFramework newFramework) { }
	}

	sealed class UpgradableCppProject : UpgradableProject
	{
		public override bool IsBuiltByDotNet => false;
	}

	// No MSBuild evaluation: only what the search reads is set.
	T Add<T>(string name, params IProject[] references) where T : PlainProject
	{
		var project = AddAny<T>(name);
		project.References = references.Select(reference => (ProjectItem)new ProjectReferenceProjectItem(project, reference)).ToList();
		return project;
	}

	T AddAny<T>(string name) where T : AbstractProject
	{
		var project = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
		void Set(string field, object value) => typeof(AbstractProject).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(project, value);
		Set("parentSolution", solution);
		Set("syncRoot", new object());
		Set("fileName", FileName.Create(Path.Combine(Path.GetTempPath(), "Toolset", name, name + ".proj")));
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

	[Fact]
	public void TheRoslynHost_GetsAllButTheCppProject_WhoseReferenceIsItsAssembly()
	{
		var library = Add<PlainProject>("Library");
		var app = Add<PlainProject>("App", library);
		string[] references = [library.FileName.ToString()];
		Assert.Equal([library, app], LanguageServiceProjectSnapshotFactory.Analysed(solution.Projects));
		Assert.Same(references, LanguageServiceProjectSnapshotFactory.AnalysedReferences(solution, references));

		var cpp = Add<CppProject>("Cpp");
		Assert.Equal([library, app], LanguageServiceProjectSnapshotFactory.Analysed(solution.Projects));
		Assert.Equal(references, LanguageServiceProjectSnapshotFactory.AnalysedReferences(solution, [cpp.FileName.ToString(), references[0]]));
	}

	[Fact]
	public void TheRoslynHost_DoesNotWaitForAProjectOutsideTheSolution()
	{
		string library = Add<PlainProject>("Library").FileName.ToString();
		Assert.Equal([library], LanguageServiceProjectSnapshotFactory.AnalysedReferences(solution, [Path.Combine(Path.GetTempPath(), "Outside.csproj"), library]));
	}

	[Fact]
	public void TheRoslynHost_GetsTheAssemblyOfAnUnloadedProject()
	{
		var library = Add<PlainProject>("Library");
		var app = Add<PlainProject>("App", library);
		Assert.False(LanguageServiceProjectSnapshotFactory.RefersToBuiltAssemblies(solution));

		var unloaded = AddAny<UnloadedProject>("Unloaded");
		app.References.Add(new ProjectReferenceProjectItem(app, unloaded));
		Assert.Equal([library, app], LanguageServiceProjectSnapshotFactory.Analysed(solution.Projects));
		Assert.Equal([library.FileName.ToString()], LanguageServiceProjectSnapshotFactory.AnalysedReferences(solution, [library.FileName.ToString(), unloaded.FileName.ToString()]));
		// A build replaces that assembly under the same path.
		Assert.True(LanguageServiceProjectSnapshotFactory.RefersToBuiltAssemblies(solution));
	}

	[Fact]
	public void TheUpgradeView_DoesNotListACppProject()
	{
		Add<UpgradableCppProject>("Cpp");
		Assert.Empty(UpgradeViewContent.ProjectsOf(solution));

		var old = Add<UpgradableProject>("Old");
		Assert.Equal([old], UpgradeViewContent.ProjectsOf(solution));
	}

	[Fact]
	public void AfterABuildOfTheCppProject_WhatRefersToItIsAnalysedAgain()
	{
		var library = Add<PlainProject>("Library");
		var app = Add<PlainProject>("App", library);
		Assert.Equal([library], CSharpLanguageServiceHost.ChangedByBuild([library], solution));

		var cpp = Add<CppProject>("Cpp");
		var host = Add<PlainProject>("Host", cpp);
		Assert.Equal([cpp, host], CSharpLanguageServiceHost.ChangedByBuild([cpp], solution));
		Assert.Equal([app, library], CSharpLanguageServiceHost.ChangedByBuild([app], solution));
	}

	[Fact]
	public void ARebuiltAssembly_ChangesTheSignature_OnlyWithACppProject()
	{
		var assembly = Path.GetTempFileName();
		try {
			var snapshot = new LanguageServiceProjectSnapshot("Host.csproj", "C#", [], [assembly], [], [], null, null);
			string with = CSharpLanguageServiceHost.Signature(snapshot, true), without = CSharpLanguageServiceHost.Signature(snapshot, false);
			Assert.Equal(with, CSharpLanguageServiceHost.Signature(snapshot, true));
			File.SetLastWriteTimeUtc(assembly, File.GetLastWriteTimeUtc(assembly).AddMinutes(1));
			Assert.NotEqual(with, CSharpLanguageServiceHost.Signature(snapshot, true));
			Assert.Equal(without, CSharpLanguageServiceHost.Signature(snapshot, false));
		} finally {
			File.Delete(assembly);
		}
	}

	[Fact]
	public async Task TheEngineOfTheSdk_GetsOnlyWhatHasNoCppProject_WithItsOwnOptions()
	{
		var plain = Add<PlainProject>("Plain");
		var app = Add<PlainProject>("App", plain);
		var options = new ProjectBuildOptions(BuildTarget.Build) { Configuration = "Debug", Platform = "AnyCPU" };
		var engine = (Engine)(object)SD.MSBuildEngine;
		using var progress = new DummyProgressMonitor();

		await plain.BuildAsync(options, null!, progress);
		await app.BuildAsync(options, null!, progress);
		var cpp = Add<CppProject>("Cpp");
		var dependent = Add<PlainProject>("Dependent", cpp);
		await cpp.BuildAsync(options, null!, progress);
		await dependent.BuildAsync(options, null!, progress);
		await app.BuildAsync(options, null!, progress);

		Assert.Equal([plain, app, app], engine.Builds.Select(build => build[0]));
		Assert.All(engine.Builds, build => Assert.Same(options, build[1]));
		Assert.Empty(options.Properties);
		Assert.Equal([cpp, dependent], cpp.Built);
		// What a restore and the resolution of references set in the environment.
		Assert.Empty(plain.ToolsetProperties);
	}
}
