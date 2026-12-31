using System.Reflection;
using System.Text;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.PackageManagement;
using ICSharpCode.PackageManagement.Design;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Restore Packages menu commands: which dotnet they start, and that Restricted Mode stops them.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class RestorePackagesCommandTests : IDisposable
{
	readonly string temp = Directory.CreateTempSubdirectory("RestorePackages-").FullName;
	readonly Output output = new();
	readonly Starter starter = new();

	public RestorePackagesCommandTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IOutputPad), DispatchProxy.Create<IOutputPad, Stub>());
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();	// with its settings, also the chosen SDK
		Directory.Delete(temp, recursive: true);
	}

	[Fact]
	public async Task RestoresTheSolutionWithTheSdkChosenInOptions()
	{
		string sdk = SelectSdk("10.0.401");
		string? inherited = Environment.GetEnvironmentVariable("MSBUILD_EXE_PATH");
		Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", "/inherited/MSBuild.dll");
		try {
			await Command().RunAsync();
		} finally {
			Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", inherited);
		}

		var start = Assert.Single(starter.Started);
		Assert.Equal(Path.Combine(sdk, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), start.Executable);
		Assert.Equal(new[] { "restore", SolutionFile }, start.Arguments);
		Assert.Equal(temp, start.WorkingDirectory);
		var environment = start.Environment!.ToDictionary(pair => pair.Key, pair => pair.Value);
		Assert.Equal(sdk, environment["DOTNET_ROOT"]);
		Assert.DoesNotContain("MSBUILD_EXE_PATH", environment.Keys);
		Assert.Contains("restored", output.Text.ToString());
	}

	[Fact]
	public async Task RestrictedMode_StartsNothingAndSaysWhy_UntilTheWorkspaceIsTrusted()
	{
		SelectSdk("10.0.401");
		Directory.CreateDirectory(Path.Combine(temp, ".git"));
		var trust = new WorkspaceTrustService(Path.Combine(temp, "config", "workspace-trust.json"), enabled: true);
		SD.Services.AddService(typeof(IWorkspaceTrustService), trust);
		trust.SetCurrentWorkspace(temp);

		await Command().RunAsync();
		Assert.Empty(starter.Started);
		Assert.Contains("Restricted Mode", output.Text.ToString());

		trust.Trust(temp);
		await Command().RunAsync();
		Assert.Single(starter.Started);
	}

	[Fact]
	public async Task WithoutAUsableSdk_StartsNothingAndNamesTheOption()
	{
		DotNetSdkService.SelectedSdkRootPath = Path.Combine(temp, "missing");
		await Command().RunAsync();
		Assert.Empty(starter.Started);
		Assert.Contains("Tools > Options > .NET SDK", output.Text.ToString());
	}

	[Fact]
	public void TheSolutionsGlobalJsonPicksTheVersionInTheChosenSdk()
	{
		string sdk = SelectSdk("10.0.401", "10.0.200");
		File.WriteAllText(Path.Combine(temp, "global.json"), """{ "sdk": { "version": "10.0.200" } }""");
		var choice = DotNetSdkService.ResolveSdkForSolution(Solution());
		Assert.Equal("10.0.200", choice.Version);
		Assert.True(DotNetSdkService.SameRoot(sdk, choice.Sdk.RootPath));
	}

	/// <summary>What the Manage Packages dialog does after it changed a project; in a web page only the registered starter starts anything.</summary>
	[Fact]
	public void AChangedProject_IsRestoredThroughTheIdesStarter_AndAFailureNamesItsError()
	{
		SelectSdk("10.0.401");
		SD.Services.AddService(typeof(IProgramProcessStarter), starter);
		string project = Path.Combine(temp, "App.csproj");
		var sdk = DotNetSdkService.ResolveSdkForSolution(Solution());

		Assert.Null(RestoreStartInfo.Run(project, null, sdk, null, CancellationToken.None, out bool started));
		Assert.True(started);
		Assert.Equal(new[] { "restore", project }, Assert.Single(starter.Started).Arguments);

		starter.ExitCode = 1;
		starter.Text = "  Determining projects to restore...\nApp.csproj : error NU1101: Unable to find package Nothing.\n";
		Assert.Contains("NU1101: Unable to find package Nothing.", RestoreStartInfo.Run(project, null, sdk, null, CancellationToken.None, out _));

		string? line = null;
		Assert.DoesNotContain("App.csproj", RestoreStartInfo.Run(project, null, sdk, read => line = read, CancellationToken.None, out _));
		Assert.Equal("App.csproj : error NU1101: Unable to find package Nothing.", line);
	}

	[Fact]
	public void TheOutputOfARestore_IsReportedWhileItIsRead()
	{
		const string text = "  Determining projects...\r\n\r\n  Restored A.csproj (in 84 ms).\n  Restored B.csproj (in 9 ms).\nThe last line";
		var lines = new List<string>();

		Assert.Equal(text, RestoreStartInfo.ReadToEnd(new Pieces(text, 7), lines.Add)); // for the log: every character
		Assert.Equal(new[] { "Determining projects...", "Restored A.csproj (in 84 ms).", "Restored B.csproj (in 9 ms)." }, lines);

		lines.Clear();
		RestoreStartInfo.ReadToEnd(new StringReader(text), lines.Add);
		Assert.Equal(new[] { "Restored B.csproj (in 9 ms)." }, lines); // came at once: only the last
	}

	/// <summary>A program that writes a few characters at a time.</summary>
	sealed class Pieces(string text, int size) : StringReader(text)
	{
		public override int Read(char[] buffer, int index, int count) => base.Read(buffer, index, Math.Min(count, size));
	}

	[Fact]
	public void SeveralChangedProjects_AreRestoredWithOneStart_AndEachFailureNamesItsProject()
	{
		SelectSdk("10.0.401");
		SD.Services.AddService(typeof(IProgramProcessStarter), starter);
		string app = Path.Combine(temp, "App;1.csproj"), lib = Path.Combine(temp, "Lib.csproj");
		var sdk = DotNetSdkService.ResolveSdkForSolution(Solution());

		IReadOnlyDictionary<string, string> RunAll() => RestoreStartInfo.RunAll(new[] { app, lib }, null, sdk, null, CancellationToken.None, out _);
		Assert.Empty(RunAll());
		string file = Assert.Single(starter.Started).Arguments[1];
		Assert.False(File.Exists(file));
		Assert.Equal(temp, starter.Started[0].WorkingDirectory);
		Assert.Contains("App%3b1.csproj", RestoreStartInfo.CreateRestoreAllProject(new[] { app, lib }));

		starter.ExitCode = 1;
		starter.Text = "  OpenDevelop-restored:" + app + "\n" + lib + " : error NU1101: Unable to find package Nothing. [/tmp/all.proj]\n";
		var failure = Assert.Single(RunAll());
		Assert.Equal(lib, failure.Key);
		Assert.Equal("NU1101: Unable to find package Nothing.", failure.Value);

		starter.Text = "The SDK is damaged.\n";
		Assert.Equal(new[] { app, lib }, RunAll().Keys); // none is known to be restored
	}

	string SolutionFile => Path.Combine(temp, "App.slnx");

	string SelectSdk(params string[] versions)
	{
		string root = Path.Combine(temp, "sdk root");
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "");
		foreach (string version in versions)
			Directory.CreateDirectory(Path.Combine(root, "sdk", version));
		DotNetSdkService.SelectedSdkRootPath = root;
		return root;
	}

	RestorePackagesCommand Command() => new(output, new FakePackageManagementSolution { FileName = SolutionFile },
		() => DotNetSdkService.ResolveSdkForSolution(Solution()), starter);

	ISolution Solution()
	{
		var solution = DispatchProxy.Create<ISolution, Stub>();
		((Stub)(object)solution).Values["get_FileName"] = FileName.Create(SolutionFile);
		((Stub)(object)solution).Values["get_Projects"] = new SimpleModelCollection<IProject>();
		return solution;
	}

	/// <summary>Any interface: returns the values set for it, otherwise the default.</summary>
	public class Stub : DispatchProxy
	{
		public Dictionary<string, object> Values { get; } = new();

		protected override object? Invoke(MethodInfo? method, object?[]? args) => Values.GetValueOrDefault(method!.Name);
	}

	sealed class Output : IPackageManagementOutputMessagesView, IOutputCategory
	{
		public StringBuilder Text { get; } = new();
		public IOutputCategory OutputCategory => this;
		public string DisplayName => "Packages";
		public void Activate(bool bringPadToFront) { }
		public void Clear() => Text.Clear();
		public void AppendLine(string message) => Text.AppendLine(message);
		public void AppendText(RichText text) => Text.Append(text.Text);
		public void AppendLine(RichText text) => Text.AppendLine(text.Text);
	}

	sealed class Starter : IProgramProcessStarter
	{
		public List<ProgramProcessStart> Started { get; } = new();
		public string Text { get; set; } = "restored\n";
		public int ExitCode { get; set; }

		public IProgramProcess Start(ProgramProcessStart start)
		{
			Started.Add(start);
			return new Ended(Text, ExitCode);
		}
	}

	sealed class Ended(string text, int exitCode) : IProgramProcess
	{
		public int? ProcessId => null;
		public Stream? StandardInput => null;
		public Stream? StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes(text));
		public Stream? StandardError => null;
		public Task<int> Exit => Task.FromResult(exitCode);
		public bool WaitForExit(int millisecondsTimeout) => true;
		public void Kill(bool entireProcessTree) { }
		public void Dispose() { }
	}
}
