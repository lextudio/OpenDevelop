using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using OpenDevelop.Extensibility.Designers;
using Xunit;

namespace OpenDevelop.Base.Tests;

// How the design canvas starts a host that is not a .NET program (DesignerHost.Executable). The host is the program of
// OpenDevelop.DesignerHost.Fixture. In the collection of the tests that change the services, since a start asks for the
// trust in the workspace.
[Collection(ProcessWideStateCollection.Name)]
public sealed class NativeDesignerHostTests : IDisposable
{
	const string Fixture = "OpenDevelop.DesignerHost.Fixture";

	/// <summary>Notes the declared path, and may put a program it "built" in its place.</summary>
	sealed class Launcher : DesignerHostLauncher
	{
		public string? Program { get; init; }
		public bool Fails { get; init; }
		public string? Declared { get; private set; }

		public override async Task<string> PrepareAsync(string hostPath, CancellationToken cancellationToken)
		{
			await Task.Yield();
			Declared = hostPath;
			return Program ?? hostPath;
		}

		public override void ConfigureProcess(ProcessStartInfo startInfo)
		{
			// The fixture is a .NET program after all, and finds its runtime where the tests found theirs.
			startInfo.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
			if (Fails)
				startInfo.Environment["DESIGNER_HOST_FIXTURE_FAILS"] = "1";
		}
	}

	readonly string directory = Path.Combine(Path.GetTempPath(), "od native host " + Guid.NewGuid().ToString("N"));

	public NativeDesignerHostTests()
	{
		Directory.CreateDirectory(directory);
		SD.InitializeForUnitTests();
	}

	public void Dispose()
	{
		SD.InitializeForUnitTests();
		// Windows keeps the file of a program for a moment after its end.
		for (int attempt = 1; ; attempt++) {
			try {
				Directory.Delete(directory, recursive: true);
				return;
			} catch (Exception exception) when (attempt < 50 && (exception is IOException or UnauthorizedAccessException)) {
				Thread.Sleep(100);
			}
		}
	}

	/// <summary>Puts the fixture into a folder of the add-in, without the permission to run, as unpacking an add-in leaves it.</summary>
	string Deploy(string folder)
	{
		string target = Path.Combine(directory, folder);
		Directory.CreateDirectory(target);
		foreach (string file in Directory.GetFiles(AppContext.BaseDirectory, Fixture + "*"))
			File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
		string program = Path.Combine(target, OperatingSystem.IsWindows() ? Fixture + ".exe" : Fixture);
		Assert.True(File.Exists(program), program);
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		return program;
	}

	/// <summary>Starts what the add-in in <see cref="directory"/> declares. The hosts of one key are shared, so each test has its own.</summary>
	Task<ContributedDesignerHostClient> StartAsync(Launcher launcher)
	{
		var descriptor = new ContributedDesignerDescriptor("Test.Native", "Design", directory, "Host/" + Fixture, DesignerHostRuntime.Executable, directory, null) {
			HostLauncher = new(() => launcher),
		};
		return ContributedDesignerHostClient.CreateAsync(descriptor.ResolveLaunch(FileName.Create(Path.Combine(directory, "unit1.lfm"))), TestContext.Current.CancellationToken);
	}

	/// <param name="endsByItself">Waits for the end that comes some seconds after the last document is closed.</param>
	static async Task OpenAndEndAsync(ContributedDesignerHostClient client, string program, bool endsByItself)
	{
		Process process;
		try {
			process = Process.GetProcessById(client.ProcessId);
			Assert.Equal(Path.GetFileName(program), Path.GetFileName(process.MainModule!.FileName));
			Assert.Equal("fixture", client.Runtime);
			Assert.Equal("TButton", Assert.Single(client.Toolbox).TypeName);

			var state = await client.OpenAsync(new DesignerDocumentSnapshot {
				Version = 1, Files = { new DesignerSourceFileSnapshot { FileName = "unit1.lfm", Text = "object Form1: TForm1" } },
			}, TestContext.Current.CancellationToken);
			Assert.True(state.Accepted);
			Assert.Equal("object Form1: TForm1", state.RootType);
			Assert.Equal(("Form1", 320.5), (state.Tree!.Id, state.Tree.Width));
		} finally {
			client.Dispose();
		}
		using (process) {
			if (!endsByItself)
				process.Kill();
			await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensADocumentAndEndsWithIt(bool perPlatform)
	{
		string program = Deploy(perPlatform ? Path.Combine("Host", ContributedDesignerDescriptor.PortableIdentifier(RuntimeInformation.RuntimeIdentifier)) : "Host");
		var launcher = new Launcher();
		var client = await StartAsync(launcher);
		Assert.Equal(program, launcher.Declared);
		await OpenAndEndAsync(client, program, endsByItself: !perPlatform);
	}

	[Fact]
	public async Task StartsTheProgramThatTheLauncherBuilt()
	{
		string program = Deploy("built here");
		var launcher = new Launcher { Program = program };
		var client = await StartAsync(launcher);
		Assert.Equal(Path.Combine(directory, "Host", Path.GetFileName(program)), launcher.Declared);
		await OpenAndEndAsync(client, program, endsByItself: false);
	}

	[Fact]
	public async Task AHostThatDiesAtOnceSaysWhy()
	{
		Deploy("Host");
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(new Launcher { Fails = true }));
		Assert.Contains("exit code 3", error.Message);
		Assert.Contains("no display", error.Message);
	}

	[Fact]
	public async Task AHostThatIsNotThereIsNamed()
	{
		string missing = Path.Combine(directory, "missing");
		var error = await Assert.ThrowsAsync<FileNotFoundException>(() => StartAsync(new Launcher { Program = missing }));
		Assert.Equal(missing, error.FileName);
		Assert.Contains("folder " + ContributedDesignerDescriptor.PortableIdentifier(RuntimeInformation.RuntimeIdentifier), error.Message);
	}

	[Fact]
	public async Task ARestrictedWorkspaceNeitherBuildsNorStartsIt()
	{
		SD.Services.AddService(typeof(IWorkspaceTrustService), DispatchProxy.Create<IWorkspaceTrustService, TerminalOpenerTests.Restricted>());
		var launcher = new Launcher();
		await Assert.ThrowsAsync<WorkspaceNotTrustedException>(() => StartAsync(launcher));
		Assert.Null(launcher.Declared);
	}
}
