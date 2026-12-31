#nullable enable
using System.IO.Pipelines;
using System.Text;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.PackageManagement;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Workbench;
using NuGet;
using ProjectCollection = Microsoft.Build.Evaluation.ProjectCollection;
using Xunit;

namespace OpenDevelop.Base.Tests;

// What a package operation leaves behind when a restore fails or the user cancels it: as in Visual Studio, what was not
// restored is what it was before. The projects are real, dotnet is a stub.
[Collection(ProcessWideStateCollection.Name)]
public sealed class PackageChangeBatchTests : IDisposable
{
	const string Json = "Newtonsoft.Json", Serilog = "Serilog";

	sealed class LoadedProject(ProjectLoadInformation information) : MSBuildBasedProject(information)
	{
		public override ProjectItem CreateProjectItem(IProjectItemBackendStore item) => new UnknownProjectItem(this, item);
	}

	sealed class Settings(string directory) : PropertyServiceImpl
	{
		public override DirectoryName ConfigDirectory => DirectoryName.Create(directory);
	}

	readonly string directory = Directory.CreateTempSubdirectory("od-package-batch").FullName;
	readonly ProjectCollection collection = new();
	readonly IMSBuildSolution solution;
	readonly IPackageManagementProjectService projectService;
	readonly List<MSBuildBasedProject> projects = new();
	readonly Dotnet dotnet = new();
	readonly List<Exception> errors = new();

	public PackageChangeBatchTests()
	{
		Assert.True(SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10)));
		SD.InitializeForUnitTests();
		MSBuildInternals.InitializeMSBuildEnvironment(); // with the real SDK, not the one made up below
		SD.Services.RemoveService(typeof(ICSharpCode.Core.IPropertyService));
		SD.Services.AddService(typeof(ICSharpCode.Core.IPropertyService), new Settings(directory));
		SD.Services.AddService(typeof(IMSBuildEngine), FileChangeWatcherTests.Answering<IMSBuildEngine>.Create((name, _) => name == "get_GlobalBuildProperties" ? new Dictionary<string, string>() : null));
		SD.Services.AddService(typeof(IMessageLoop), FileChangeWatcherTests.Answering<IMessageLoop>.Create((name, arguments) => name == "InvokeIfRequired" ? ((Delegate)arguments[0]!).DynamicInvoke() : null));
		SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((_, _) => null));
		SD.Services.AddService(typeof(IProgramProcessStarter), dotnet);
		string sdk = Path.Combine(directory, "sdk-root");
		Directory.CreateDirectory(Path.Combine(sdk, "sdk", "11.0.100"));
		File.WriteAllText(Path.Combine(sdk, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "");
		SD.Services.AddService(typeof(BundledDotNetSdk), new BundledDotNetSdk(sdk));
		solution = FileChangeWatcherTests.Answering<IMSBuildSolution>.Create((name, _) => name == "get_MSBuildProjectCollection" ? collection : null);
		projectService = FileChangeWatcherTests.Answering<IPackageManagementProjectService>.Create((name, arguments) => {
			if (name == "Save")
				((IProject)arguments[0]!).Save();
			return null;
		});
	}

	public void Dispose()
	{
		foreach (var project in projects)
			project.Dispose();
		collection.Dispose();
		SD.TearDownForUnitTests();
		Directory.Delete(directory, true);
	}

	// The condition makes the version readable without the SDK that such a project needs for its evaluation.
	MSBuildBasedProject AddProject(string name, params (string Id, string? Version)[] references)
	{
		string file = Path.Combine(directory, name + ".csproj"), central = Path.Combine(directory, "Directory.Packages.props");
		File.WriteAllText(file, "<Project>\r\n"
			+ (File.Exists(central) ? "  <PropertyGroup>\r\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\r\n    <DirectoryPackagesPropsPath>" + central + "</DirectoryPackagesPropsPath>\r\n  </PropertyGroup>\r\n  <Import Project=\"" + central + "\" />\r\n" : "")
			+ "  <ItemGroup>\r\n    <None Include=\"a.txt\" />\r\n"
			+ string.Concat(references.Select(reference => $"    <PackageReference Include=\"{reference.Id}\"{(reference.Version == null ? "" : $" Version=\"{reference.Version}\"")} Condition=\"true\" />\r\n"))
			+ "  </ItemGroup>\r\n</Project>\r\n", new UTF8Encoding(true));
		var project = new LoadedProject(new ProjectLoadInformation(solution, FileName.Create(file), name) { ActiveProjectConfiguration = new ConfigurationAndPlatform("Debug", "AnyCPU") });
		projects.Add(project);
		return project;
	}

	string AddCentralFile(params (string Id, string Version)[] versions)
	{
		string file = Path.Combine(directory, "Directory.Packages.props");
		File.WriteAllText(file, "<Project>\r\n  <!-- ours -->\r\n  <ItemGroup>\r\n" + string.Concat(versions.Select(package => $"    <PackageVersion  Include=\"{package.Id}\"   Version=\"{package.Version}\" />\r\n")) + "  </ItemGroup>\r\n</Project>\r\n");
		return file;
	}

	(string, Action) Set(MSBuildBasedProject project, string id, string version) =>
		(project.Name, () => new SdkStylePackageReferenceService(project, projectService).AddPackageReference(id, version));

	(string, Action) Remove(MSBuildBasedProject project, string id) =>
		(project.Name, () => new SdkStylePackageReferenceService(project, projectService).RemovePackageReference(id));

	/// <summary>Runs the changes as an operation of the dialog, and returns what the status line says after it.</summary>
	async Task<string> Run(params (string, Action)[] changes)
	{
		Task? operation = PackageOperationGate.Run(() => PackageChangeBatch.Run(changes, null), errors.Add);
		await Assert.IsAssignableFrom<Task>(operation).WaitAsync(TimeSpan.FromSeconds(30));
		return errors.Count > 0 ? Assert.Single(errors).Message : PackageOperationProgress.Result;
	}

	static byte[] Content(MSBuildBasedProject project) => File.ReadAllBytes(project.FileName.ToString());
	static string? Version(MSBuildBasedProject project, string id) => SolutionPackages.CollectAll(project).GetValueOrDefault(id);

	/// <summary>The first evaluation of a project sets the SDK for the whole process, and all programs that later tests start inherit it.</summary>
	[Fact]
	public void TheMadeUpSdkIsNotThatOfTheTestProcess()
	{
		Assert.Null(Version(AddProject("App"), Json));
		foreach (string name in new[] { "DOTNET_ROOT", "DOTNET_HOST_PATH", "MSBuildSDKsPath", "MSBuildToolsPath" })
			Assert.DoesNotContain("od-package-batch", Environment.GetEnvironmentVariable(name) ?? "");
	}

	[Fact]
	public async Task AProjectWhoseRestoreFailsGoesBackAndTheOthersStay()
	{
		MSBuildBasedProject app = AddProject("App", (Json, "13.0.1")), lib = AddProject("Lib", (Json, "12.0.1"));
		byte[] before = Content(app);
		dotnet.Failing.Add("App");

		string status = await Run(Set(app, Json, "13.0.4"), Set(lib, Json, "13.0.4"));

		Assert.Equal("Restore failed for App: NU1102: Unable to find package. App was set back to 13.0.1.", status);
		Assert.Equal(before, Content(app));
		Assert.Equal(("13.0.1", "13.0.4"), (Version(app, Json), Version(lib, Json)));
		Assert.Equal(["App Lib", "App"], dotnet.Runs); // and once more, for its assets file
	}

	[Fact]
	public async Task OneProjectGoesBackToo()
	{
		MSBuildBasedProject app = AddProject("App");
		byte[] before = Content(app);
		dotnet.Failing.Add("App");

		Assert.Equal("Restore failed for App: NU1102: Unable to find package. Set back: App.", await Run(Set(app, Json, "13.0.4")));

		Assert.Equal(before, Content(app));
		Assert.False(new SdkStylePackageReferenceService(app, projectService).IsInstalled(Json));
	}

	[Fact]
	public async Task ARemovedPackageStaysRemoved()
	{
		MSBuildBasedProject app = AddProject("App", (Json, "13.0.1"));
		dotnet.Failing.Add("App");

		Assert.Equal("Restore failed for App: NU1102: Unable to find package.", await Run(Remove(app, Json)));

		Assert.Null(Version(app, Json));
		Assert.Single(dotnet.Runs);
	}

	[Fact]
	public async Task CancelledBeforeTheFirstProjectNothingChanges()
	{
		MSBuildBasedProject app = AddProject("App", (Json, "13.0.1"));
		byte[] before = Content(app);
		(string, Action)[] changes = [Set(app, Json, "13.0.4")];
		using var cancelled = new ManualResetEventSlim();

		Task? operation = PackageOperationGate.Run(() => { cancelled.Wait(); PackageChangeBatch.Run(changes, null); }, errors.Add);
		PackageOperationGate.Cancel();
		Assert.Equal((true, false), (PackageOperationGate.IsCancelling, PackageOperationGate.CanCancel));
		cancelled.Set();
		await operation!.WaitAsync(TimeSpan.FromSeconds(30));

		Assert.Equal("Cancelled.", PackageOperationProgress.Result);
		Assert.Equal(before, Content(app));
		Assert.Empty(errors);
		Assert.Empty(dotnet.Runs);
	}

	[Fact]
	public async Task CancelledBetweenTwoProjectsBothAreWhatTheyWere()
	{
		MSBuildBasedProject app = AddProject("App", (Json, "13.0.1")), lib = AddProject("Lib", (Json, "12.0.1"));
		byte[] before = Content(app), libBefore = Content(lib);
		var (name, change) = Set(app, Json, "13.0.4");

		string status = await Run((name, () => { change(); PackageOperationGate.Cancel(); }), ("Lib", () => Assert.Fail("No further project is begun.")));

		Assert.Equal("Cancelled. App was set back to 13.0.1.", status);
		Assert.Equal(before, Content(app));
		Assert.Equal(libBefore, Content(lib));
		Assert.Empty(errors);
		Assert.Empty(dotnet.Runs);
	}

	[Fact]
	public async Task CancelledDuringTheRestoreWhatIsRestoredStays()
	{
		MSBuildBasedProject lib = AddProject("Lib", (Json, "12.0.1")), app = AddProject("App", (Json, "13.0.1")), multi = AddProject("Multi");
		byte[] before = Content(app), multiBefore = Content(multi);
		dotnet.WaitsAfter = "Lib";

		string status = await Run(Set(lib, Json, "13.0.4"), Set(app, Json, "13.0.4"), Set(multi, Json, "13.0.4"));

		Assert.Equal("Cancelled. Changed: Lib. Set back: App, Multi.", status);
		Assert.Equal("13.0.4", Version(lib, Json));
		Assert.Equal(before, Content(app));
		Assert.Equal(multiBefore, Content(multi));
		Assert.Empty(errors);
		Assert.True(dotnet.WasKilledWithItsChildren);
		Assert.Equal(["Lib App Multi", "App Multi"], dotnet.Runs);
	}

	[Fact]
	public async Task AClickThatComesTooLateCancelsNothing()
	{
		MSBuildBasedProject app = AddProject("App", (Json, "13.0.1"));
		dotnet.AtTheEnd = PackageOperationGate.Cancel;

		await Run(Set(app, Json, "13.0.4"));
		PackageOperationGate.Cancel();

		Assert.Equal("13.0.4", Version(app, Json));
		Assert.Equal("", PackageOperationProgress.Result);
		Assert.False(PackageOperationGate.IsCancelling);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task WhatWasChangedInTheMeantimeStays(bool onDisk)
	{
		MSBuildBasedProject app = AddProject("App", (Json, "13.0.1"));
		dotnet.Failing.Add("App");
		string file = app.FileName.ToString();
		dotnet.AtTheEnd = () => {
			if (onDisk)
				File.AppendAllText(file, "<!-- mine -->");
			else
				app.PerformUpdateOnProjectFile(() => app.MSBuildProjectFile.AddProperty("Mine", "yes"));
		};

		string status = await Run(Set(app, Json, "13.0.4"));

		Assert.Equal("Restore failed for App: NU1102: Unable to find package. Not set back, because the file has other changes or cannot be written: App.csproj.", status);
		Assert.Contains("13.0.4", File.ReadAllText(file));
		if (onDisk)
			Assert.EndsWith("<!-- mine -->", File.ReadAllText(file));
		else
			Assert.Equal("yes", app.GetEvaluatedProperty("Mine"));
	}

	[Fact]
	public async Task ACentralVersionGoesBackForAllAndTheOthersStay()
	{
		string central = AddCentralFile((Json, "13.0.1"), (Serilog, "3.0.0"));
		string before = File.ReadAllText(central);
		MSBuildBasedProject app = AddProject("App", (Json, null)), lib = AddProject("Lib", (Json, null), (Serilog, null));
		dotnet.Failing.Add("App");

		string status = await Run(Set(app, Json, "13.0.4"), Set(lib, Json, "13.0.4"), Set(lib, Serilog, "4.0.0"));

		Assert.Equal("Restore failed for App: NU1102: Unable to find package. Set back: App. Set back: Lib. The central version was set back for all projects: Newtonsoft.Json.", status);
		Assert.Equal(("13.0.1", "13.0.1", "4.0.0"), (Version(app, Json), Version(lib, Json), Version(lib, Serilog)));
		Assert.Contains("\"4.0.0\"", File.ReadAllText(central));

		errors.Clear();
		dotnet.Runs.Clear();
		dotnet.Failing.Add("Lib");
		await Run(Set(lib, Serilog, "5.0.0"));
		Assert.Equal("4.0.0", Version(lib, Serilog));
		File.WriteAllText(central, before);
		errors.Clear();
		dotnet.Runs.Clear();
		await Run(Set(app, Json, "13.0.4"), Set(lib, Serilog, "4.0.0"));
		Assert.Equal(before, File.ReadAllText(central)); // to the last blank
	}

	[Fact]
	public async Task AReferenceDoesNotStayWithoutItsCentralVersion()
	{
		string central = AddCentralFile((Serilog, "3.0.0"));
		byte[] before = File.ReadAllBytes(central);
		MSBuildBasedProject app = AddProject("App"), lib = AddProject("Lib");
		byte[] libBefore = Content(lib);
		dotnet.Failing.Add("App");

		await Run(Set(app, Json, "13.0.4"), Set(lib, Json, "13.0.4"));

		Assert.Equal(before, File.ReadAllBytes(central));
		Assert.Equal(libBefore, Content(lib));
	}

	/// <summary>Reads what is to be restored, and writes what dotnet would.</summary>
	sealed class Dotnet : IProgramProcessStarter
	{
		public readonly HashSet<string> Failing = new();
		public readonly List<string> Runs = new();
		public string? WaitsAfter;
		public Action? AtTheEnd;
		public bool WasKilledWithItsChildren;

		public IProgramProcess Start(ProgramProcessStart start)
		{
			string file = start.Arguments[1];
			string[] files = file.EndsWith(".proj") ? XDocument.Load(file).Descendants("ProjectToRestore").Select(item => item.Attribute("Include")!.Value).ToArray() : [file];
			Runs.Add(string.Join(' ', files.Select(Path.GetFileNameWithoutExtension)));
			var process = new Process(this);
			_ = Task.Run(() => process.Restore(files, first: Runs.Count == 1));
			return process;
		}
	}

	sealed class Process(Dotnet dotnet) : IProgramProcess
	{
		readonly Pipe output = new();
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly ManualResetEventSlim killed = new();

		public void Restore(string[] files, bool first)
		{
			using (Stream stream = output.Writer.AsStream())
			using (var writer = new StreamWriter(stream) { AutoFlush = true }) {
				bool failed = false;
				foreach (string file in files) {
					string name = Path.GetFileNameWithoutExtension(file);
					if (first && dotnet.Failing.Contains(name)) {
						failed = true;
						writer.WriteLine(file + " : error NU1102: Unable to find package. [/tmp/all.proj]");
						continue;
					}
					writer.WriteLine("  OpenDevelop-restored:" + file);
					if (first && dotnet.WaitsAfter == name) {
						PackageOperationGate.Cancel();
						failed = killed.Wait(TimeSpan.FromSeconds(20));
						break;
					}
				}
				// A real restore takes longer than the 15 ms after which the clock of Windows moves. Without that, a file that is
				// set back has the time of the change, and nobody sees that it is another one.
				Thread.Sleep(50);
				if (first)
					dotnet.AtTheEnd?.Invoke();
				exit.TrySetResult(failed ? 1 : 0);
			}
		}

		public int? ProcessId => null;
		public Task<int> Exit => exit.Task;
		public Stream? StandardInput => null;
		public Stream? StandardOutput => output.Reader.AsStream();
		public Stream? StandardError => null;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
		public void Dispose() { }

		public void Kill(bool entireProcessTree)
		{
			dotnet.WasKilledWithItsChildren = entireProcessTree;
			killed.Set();
		}
	}
}
