using System.Reflection;
using ICSharpCode.PackageManagement;
using ICSharpCode.PackageManagement.Design;
using ICSharpCode.SharpDevelop.Project;
using NuGet;
using Xunit;

namespace OpenDevelop.Base.Tests;

// A row of the Updates tab of Manage Packages offers the update, although the project counts the package as installed:
// for an SDK-style project that goes by the id, whatever the version.
[Collection(nameof(PackageOperationGate))]
public sealed class UpdatedPackageRowTests
{
	readonly FakePackageManagementSolution solution = new();
	readonly ActionRunner runner = new();
	readonly LineLog log = new();

	FakePackageManagementProject Project => solution.FakeProjectToReturnFromGetProject;

	public UpdatedPackageRowTests()
	{
		// The operation of the test before may just be ending; a second one is refused meanwhile.
		Assert.True(SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10)));
		solution.FakeActiveMSBuildProject = DispatchProxy.Create<IProject, NamedProject>();
		Project.UsesPackageReferences = true;
		Project.FakePackages.Add(new FakePackage("Newtonsoft.Json", "13.0.1"));
	}

	UpdatedPackageViewModel Row(string id = "Newtonsoft.Json") => new(
		new Parent(), new PackageFromRepository(new FakePackage(id, "13.0.3"), new FakePackageRepository()),
		new SelectedProjectsForUpdatedPackages(solution), new PackageManagementEvents(), runner, log);

	[Fact]
	public void OffersTheUpdateOfAnInstalledPackage() => Assert.True(Row().IsUpdateAvailable);

	[Fact]
	public void OffersNoUpdateOfAPackageTheProjectDoesNotReference() => Assert.False(Row("Other").IsUpdateAvailable);

	[Fact]
	public void KeepsTheManageButtonWithSeveralProjects()
	{
		solution.FakeActiveMSBuildProject = null;
		solution.FakeMSBuildProjects.Add(DispatchProxy.Create<IProject, NamedProject>());
		solution.FakeMSBuildProjects.Add(DispatchProxy.Create<IProject, NamedProject>());

		Assert.False(Row().IsUpdateAvailable);
	}

	[Fact]
	public void ARowOfAnotherTabOffersNoUpdate() => Assert.False(new PackageViewModel(
		new Parent(), new PackageFromRepository(new FakePackage("Newtonsoft.Json", "13.0.3"), new FakePackageRepository()),
		new PackageManagementSelectedProjects(solution), new PackageManagementEvents(), runner, log).IsUpdateAvailable);

	[Fact]
	public async Task TheButtonUpdatesToTheVersionOfTheRow()
	{
		Row().AddPackage();

		var action = Assert.IsType<FakeUpdatePackageAction>(await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)));
		Assert.Equal("13.0.3", action.Package.Version.ToString());
	}

	[Fact]
	public async Task RemovingNamesTheInstalledVersion()
	{
		Row().RemovePackage();

		Assert.IsType<FakeUninstallPackageAction>(await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)));
		string start = log.Lines[0];
		Assert.Contains("Uninstalling...", start);
		Assert.Contains("13.0.1", start);
		Assert.DoesNotContain("13.0.3", start);
	}

	public class NamedProject : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args) =>
			method!.ReturnType == typeof(string) ? "App" : method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
	}

	sealed class Parent : IPackageViewModelParent
	{
		public bool IncludePrerelease => false;
	}

	sealed class ActionRunner : IPackageActionRunner
	{
		public TaskCompletionSource<IPackageAction> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously); // the test must not go on inside the operation

		public void Run(IPackageAction action) => Started.TrySetResult(action);
		public void Run(IEnumerable<IPackageAction> actions) => Run(actions.Single());
	}

	sealed class LineLog : ILogger
	{
		public System.Collections.Concurrent.ConcurrentQueue<string> Queue { get; } = new();
		public string[] Lines => Queue.ToArray();

		public void Log(MessageLevel level, string message, params object[] args) => Queue.Enqueue(message);
		public FileConflictResolution ResolveFileConflict(string message) => FileConflictResolution.Ignore;
	}
}
