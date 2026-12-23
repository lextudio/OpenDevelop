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

		public IProgramProcess Start(ProgramProcessStart start)
		{
			Started.Add(start);
			return new Ended();
		}
	}

	sealed class Ended : IProgramProcess
	{
		public int? ProcessId => null;
		public Stream? StandardInput => null;
		public Stream? StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes("restored\n"));
		public Stream? StandardError => null;
		public Task<int> Exit => Task.FromResult(0);
		public bool WaitForExit(int millisecondsTimeout) => true;
		public void Kill(bool entireProcessTree) { }
		public void Dispose() { }
	}
}
