using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

// How the design canvas starts a host that is not a .NET program (DesignerHost.Executable). In the collection of the
// tests that change the services, since a start asks for the trust in the workspace.
[Collection(ProcessWideStateCollection.Name)]
public sealed class NativeDesignerHostTests : IDisposable
{
	/// <summary>Puts a program it "built" in the place of the declared one.</summary>
	sealed class BuildingLauncher(string program) : DesignerHostLauncher
	{
		public string? Declared { get; private set; }

		public override async Task<string> PrepareAsync(string hostPath, CancellationToken cancellationToken)
		{
			await Task.Yield();
			Declared = hostPath;
			return program;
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
		Directory.Delete(directory, recursive: true);
	}

	string Declared => Path.Combine(directory, "declared");

	/// <summary>A shell script without the permission to run, as unpacking an add-in leaves it.</summary>
	string Script(string command)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fixture is a shell script.");
		string path = Path.Combine(directory, "built host");
		File.WriteAllText(path, "#!/bin/sh\n" + command + "\n");
		return path;
	}

	/// <summary>The hosts of one key are shared, so each test has its own.</summary>
	Task<ContributedDesignerHostClient> StartAsync(DesignerHostLauncher launcher) => ContributedDesignerHostClient.CreateAsync(
		new ContributedDesignerLaunch("Test.Native", Declared, directory, null, null) { IsExecutable = true, Launcher = launcher },
		TestContext.Current.CancellationToken);

	[Fact]
	public async Task OpensADocumentAndEndsWithIt()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipWhen(node == null, "Node is required for the fixture.");
		var launcher = new BuildingLauncher(Script($"exec \"{node}\" \"{Path.Combine(AppContext.BaseDirectory, "DesignHostFixture.js")}\" \"$@\""));
		var client = await StartAsync(launcher);
		Process? process = null;
		try {
			process = Process.GetProcessById(client.ProcessId);
			Assert.Equal(Declared, launcher.Declared);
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
		using (process)
			await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
	}

	[Fact]
	public async Task AHostThatDiesAtOnceSaysWhy()
	{
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(new BuildingLauncher(Script("echo no display >&2; exit 3"))));
		Assert.Contains("exit code 3", error.Message);
		Assert.Contains("no display", error.Message);
	}

	[Fact]
	public async Task AHostThatIsNotThereIsNamed()
	{
		var error = await Assert.ThrowsAsync<FileNotFoundException>(() => StartAsync(new BuildingLauncher(Path.Combine(directory, "missing"))));
		Assert.Equal(Path.Combine(directory, "missing"), error.FileName);
	}

	[Fact]
	public async Task ARestrictedWorkspaceNeitherBuildsNorStartsIt()
	{
		SD.Services.AddService(typeof(IWorkspaceTrustService), DispatchProxy.Create<IWorkspaceTrustService, TerminalOpenerTests.Restricted>());
		var launcher = new BuildingLauncher(Path.Combine(directory, "missing"));
		await Assert.ThrowsAsync<WorkspaceNotTrustedException>(() => StartAsync(launcher));
		Assert.Null(launcher.Declared);
	}
}
