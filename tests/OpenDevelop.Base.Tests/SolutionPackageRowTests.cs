using System.Reflection;
using ICSharpCode.PackageManagement;
using ICSharpCode.PackageManagement.Design;
using ICSharpCode.SharpDevelop.Project;
using NuGet;
using NuGet.Frameworks;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Manage Packages for a solution with several SDK-style projects.
[Collection(nameof(PackageOperationGate))]
public sealed class SolutionPackageRowTests
{
	const string Id = "Newtonsoft.Json";

	readonly FakePackageManagementSolution solution = new() { UsesPackageReferences = true };
	readonly PackageManagementEvents events = new();
	readonly ActionRunner runner = new();

	public SolutionPackageRowTests()
	{
		// The operation of the test before may just be ending; a second one is refused meanwhile.
		Assert.True(SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10)));
	}

	FakePackageManagementProject AddProject(string name, string? version)
	{
		var project = new FakePackageManagementProject { Name = name, UsesPackageReferences = true };
		var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (version != null) {
			project.FakePackages.Add(new FakePackage(Id, version));
			packages[Id] = version;
		}
		var msbuildProject = DispatchProxy.Create<IProject, NamedProject>();
		((NamedProject)(object)msbuildProject).ProjectName = name;
		solution.FakeMSBuildProjects.Add(msbuildProject);
		solution.FakeProjectsToReturnFromGetProject[name] = project;
		solution.FakePackageReferences.Add(new ProjectPackageVersions(name, packages, Array.Empty<NuGetFramework>()));
		return project;
	}

	static PackageFromRepository Package(string version) => new(new FakePackage(Id, version), new FakePackageRepository());

	PackageViewModel InstalledRow(string version) => new(new Parent(), Package(version),
		new SelectedProjectsForInstalledPackages(solution), events, runner, NullLogger.Instance);

	UpdatedPackageViewModel UpdateRow(string version) => new(new Parent(), Package(version),
		new SelectedProjectsForUpdatedPackages(solution), events, runner, NullLogger.Instance);

	// What the dialog with the projects shows; tick changes it before OK.
	List<IPackageManagementSelectedProject> OnDialog(Action<List<IPackageManagementSelectedProject>>? tick = null)
	{
		var shown = new List<IPackageManagementSelectedProject>();
		events.SelectProjects += (_, e) => {
			shown.AddRange(e.SelectedProjects);
			tick?.Invoke(shown);
			e.IsAccepted = true;
		};
		return shown;
	}

	Task<IPackageAction[]> Actions() => runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

	[Fact]
	public async Task ManageUpdatesOnlyTheProjectsThatAreBehind()
	{
		FakePackageManagementProject app = AddProject("App", "13.0.1");
		AddProject("Lib", "13.0.3");
		AddProject("Tests", null);
		var shown = OnDialog();

		UpdateRow("13.0.3").AddOrManagePackage();

		var update = Assert.IsType<FakeUpdatePackageAction>(Assert.Single(await Actions()));
		Assert.Same(app, update.Project);
		Assert.Equal("13.0.3", update.Package.Version.ToString());
		Assert.Equal(new[] { true, false, false }, shown.Select(project => project.IsSelected));
		Assert.Equal(new[] { true, false, false }, shown.Select(project => project.IsEnabled));
		Assert.Equal(new[] { "13.0.1", "13.0.3", null }, shown.Select(project => project.InstalledVersion));
		Assert.StartsWith("Update", new SelectProjectsViewModel(shown).Prompt);
	}

	[Fact]
	public async Task ManageUpdatesTwoProjectsInOneRun()
	{
		AddProject("App", "13.0.1");
		AddProject("Lib", "12.0.1");
		OnDialog();

		UpdateRow("13.0.3").AddOrManagePackage();

		Assert.Equal(new[] { "App", "Lib" }, (await Actions()).Cast<ProcessPackageAction>().Select(action => action.Project.Name));
	}

	[Fact]
	public async Task ManageInstallsWhereTickedAndRemovesWhereCleared()
	{
		AddProject("App", "13.0.3");
		AddProject("Lib", null);
		var shown = OnDialog(projects => { projects[0].IsSelected = false; projects[1].IsSelected = true; });
		PackageViewModel row = InstalledRow("13.0.3");
		Assert.True(row.IsAdded);
		Assert.True(row.IsManaged);

		row.RemoveOrManagePackage();

		IPackageAction[] actions = await Actions();
		Assert.Equal("App", Assert.IsType<FakeUninstallPackageAction>(actions[0]).Project.Name);
		Assert.Equal("Lib", Assert.IsType<FakeInstallPackageAction>(actions[1]).Project.Name);
		Assert.StartsWith("Install", new SelectProjectsViewModel(shown).Prompt);
	}

	[Fact]
	public void AProjectWithoutPackageReferencesCannotBeTicked()
	{
		AddProject("App", "13.0.3");
		AddProject("Old", null).UsesPackageReferences = false;

		var projects = new SelectedProjectsForInstalledPackages(solution).GetProjects(Package("13.0.3"));

		Assert.Equal(new[] { true, false }, projects.Select(project => project.IsEnabled));
	}

	[Fact]
	public void UpdateAllUpdatesEachProjectOnceAndLeavesTheOthersAlone()
	{
		FakePackageManagementProject app = AddProject("App", "13.0.1"), lib = AddProject("Lib", "13.0.3");
		app.FakePackages.Add(new FakePackage("Serilog", "3.0.0"));
		var old = new FakePackageManagementProject { Name = "Old" };
		old.FakePackages.Add(new FakePackage(Id, "12.0.1"));
		solution.FakeProjects.AddRange(new[] { old, app, lib });
		var action = new UpdateSolutionPackagesAction(solution, events) { Logger = NullLogger.Instance };
		action.AddPackages(new[] { Package("13.0.3"), new PackageFromRepository(new FakePackage("Serilog", "4.0.0"), new FakePackageRepository()) });

		action.Execute();

		Assert.Equal(new[] { Id, "Serilog" }, Assert.Single(app.UpdatePackagesActionsRun).Packages.Select(package => package.Id));
		Assert.Empty(lib.UpdatePackagesActionsRun);
		Assert.Empty(old.UpdatePackagesActionsRun);
	}

	[Fact]
	public void TheListsHaveOneRowForAPackage()
	{
		ProjectPackageVersions Project(string name, string framework, params (string Id, string Version)[] packages) => new(
			name, packages.ToDictionary(package => package.Id, package => package.Version, StringComparer.OrdinalIgnoreCase), new[] { NuGetFramework.Parse(framework) });
		var projects = new[] {
			Project("App", "net11.0", (Id, "13.0.1"), ("Serilog", "4.0.0")),
			Project("Lib", "netstandard2.0", (Id.ToLowerInvariant(), "9.0.1")),
			Project("Tests", "net10.0", ("Serilog", "[3.0.0, 5.0.0)")),
		};

		Assert.Equal("13.0.1", SolutionPackageLists.Installed(projects)[Id]);
		Assert.Equal("9.0.1", SolutionPackageLists.Oldest(projects)[Id]);
		Assert.Equal("[3.0.0, 5.0.0)", SolutionPackageLists.Oldest(projects)["Serilog"]);
		Assert.Equal(2, SolutionPackageLists.Installed(projects).Count);
		Assert.Equal(new[] { "net11.0", "netstandard2.0" }, SolutionPackageLists.FrameworksOf(Id, projects).Select(framework => framework.GetShortFolderName()));
	}

	[Theory]
	[InlineData("9.0.1", "13.0.3", true)]
	[InlineData("13.0.3", "13.0.3", false)]
	[InlineData("[3.0.0, 5.0.0)", "4.0.0", true)]
	[InlineData("$(JsonVersion)", "4.0.0", false)]
	public void AVersionIsOlder(string version, string newer, bool older) => Assert.Equal(older, SolutionPackageLists.IsOlder(version, newer));

	public class NamedProject : DispatchProxy
	{
		public string ProjectName = "";

		protected override object? Invoke(MethodInfo? method, object?[]? args) =>
			method!.ReturnType == typeof(string) ? ProjectName : method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
	}

	sealed class Parent : IPackageViewModelParent
	{
		public bool IncludePrerelease => false;
	}

	sealed class ActionRunner : IPackageActionRunner
	{
		public TaskCompletionSource<IPackageAction[]> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously); // the test must not go on inside the operation

		public void Run(IPackageAction action) => Run(new[] { action });
		public void Run(IEnumerable<IPackageAction> actions) => Started.TrySetResult(actions.ToArray());
	}
}
