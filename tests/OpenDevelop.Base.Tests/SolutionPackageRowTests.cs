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
	ActionRunner runner = new();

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

	async Task<IPackageAction[]> Actions()
	{
		Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10))));
		return runner.Executed.ToArray();
	}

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
		Assert.Equal(new[] { "Updating Newtonsoft.Json to 13.0.3 in App (1 of 2)", "Updating Newtonsoft.Json to 13.0.3 in Lib (2 of 2)" }, runner.Steps);
	}

	[Fact]
	public async Task AProjectThatFailsIsNamedAndDoesNotStopTheOthers()
	{
		AddProject("App", "13.0.1");
		AddProject("Lib", "12.0.1");
		runner = new() { FailingProject = "App" };
		OnDialog();
		var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
		events.PackageOperationError += (_, e) => errors.Enqueue(e.Exception.Message);

		UpdateRow("13.0.3").AddOrManagePackage();

		Assert.Equal(2, (await Actions()).Length);
		Assert.Equal("App could not be changed: The file is locked.", Assert.Single(errors));
	}

	[Fact]
	public void TheOutputHasTheMessageOfAFailureWithoutItsStackTrace()
	{
		var output = new OutputLines();
		Exception failure = Assert.Throws<IOException>(new Action(() => throw new IOException("{App} is locked.")));

		new PackageViewModelOperationLogger(output, new FakePackage(Id, "13.0.3")).LogError(failure);

		Assert.Equal("Error: {App} is locked.", Assert.Single(output.Lines));
	}

	sealed class OutputLines : ILogger
	{
		public List<string> Lines { get; } = new();
		public void Log(MessageLevel level, string message, params object[] args) => Lines.Add(level + ": " + string.Format(message, args));
		public FileConflictResolution ResolveFileConflict(string message) => FileConflictResolution.Ignore;
	}

	[Fact]
	public async Task TheDetailsNameTheProjectsWithTheirVersions()
	{
		AddProject("App", "13.0.1");
		AddProject("Lib", "12.0.1");
		AddProject("Tests", null);
		PackageViewModel row = InstalledRow("13.0.1");
		var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		row.PropertyChanged += (_, e) => {
			if (e.PropertyName == nameof(row.HasProjectVersions))
				loaded.TrySetResult();
		};

		Assert.Empty(row.ProjectVersions);
		await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Equal(new[] { "App 13.0.1", "Lib 12.0.1" }, row.ProjectVersions.Select(project => project.Key + " " + project.Value));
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
	public void UpdateAllGoesOnAfterAProjectThatFails()
	{
		FakePackageManagementProject app = AddProject("App", "13.0.1"), lib = AddProject("Lib", "13.0.1");
		app.ExceptionThrownByUpdatePackages = new IOException("The file is locked.");
		solution.FakeProjects.AddRange(new[] { app, lib });
		int updated = 0;
		events.ParentPackagesUpdated += (_, _) => updated++;
		var action = new UpdateSolutionPackagesAction(solution, events) { Logger = NullLogger.Instance };
		action.AddPackages(new[] { Package("13.0.3") });

		string message = Assert.Throws<PackageChangesFailedException>(action.Execute).Message;

		Assert.Equal("App could not be changed: The file is locked.", message);
		Assert.Single(lib.UpdatePackagesActionsRun);
		Assert.Equal(1, updated);
	}

	[Fact]
	public void APackageOfOneTargetFrameworkCounts()
	{
		using var reader = System.Xml.XmlReader.Create(new StringReader("""
			<Project>
			  <ItemGroup>
			    <PackageReference Include="Serilog" Version="1.0.0" />
			    <PackageReference Include="Polly" Version="8.0.0" Condition="'$(TargetFramework)' == 'net11.0'" />
			  </ItemGroup>
			  <ItemGroup Condition="'$(TargetFramework)' == 'net48'">
			    <PackageReference Include="Newtonsoft.Json"><Version>9.0.1</Version></PackageReference>
			    <PackageReference Include="serilog" Version="0.9.0" />
			    <PackageReference Include="Other" Version="$(OtherVersion)" />
			  </ItemGroup>
			</Project>
			"""));
		var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Serilog"] = "1.0.0" };

		SolutionPackages.AddConditional(versions, Microsoft.Build.Construction.ProjectRootElement.Create(reader));

		Assert.Equal(new[] { "Newtonsoft.Json 9.0.1", "Polly 8.0.0", "Serilog 1.0.0" }, versions.Select(package => package.Key + " " + package.Value).Order());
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
		public System.Collections.Concurrent.ConcurrentQueue<IPackageAction> Executed { get; } = new();
		public System.Collections.Concurrent.ConcurrentQueue<string> Steps { get; } = new();
		public string? FailingProject { get; init; }

		public void Run(IPackageAction action)
		{
			Executed.Enqueue(action);
			Steps.Enqueue(PackageOperationProgress.Step?.Text ?? "");
			if (((ProcessPackageAction)action).Project.Name == FailingProject)
				throw new IOException("The file is locked.");
		}

		public void Run(IEnumerable<IPackageAction> actions) => throw new InvalidOperationException("One by one, so that one that fails does not stop the others.");
	}
}
