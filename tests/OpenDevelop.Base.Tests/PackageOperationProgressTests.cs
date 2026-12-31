using ICSharpCode.PackageManagement;
using NuGet;
using Xunit;

namespace OpenDevelop.Base.Tests;

// What the status line of Manage Packages says while an operation runs, and after it.
[Collection(nameof(PackageOperationGate))]
public sealed class PackageOperationProgressTests
{
	readonly List<PackageOperationStep> steps = new();

	public PackageOperationProgressTests() =>
		Assert.True(SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10)));

	// Notes the step after each part of the work.
	async Task<Exception?> Run(params Action[] parts)
	{
		Exception? error = null;
		Task? operation = PackageOperationGate.Run(() => {
			foreach (Action part in parts) {
				part();
				steps.Add(PackageOperationProgress.Step!);
			}
		}, exception => error = exception);
		await Assert.IsAssignableFrom<Task>(operation).WaitAsync(TimeSpan.FromSeconds(10));
		return error;
	}

	static Action Change(PackageChange change, string package, string? version, string project) =>
		() => PackageOperationProgress.Change(change, package, version, project);

	[Fact]
	public async Task OneChangeIsNotNumbered()
	{
		await Run(Change(PackageChange.Update, "Newtonsoft.Json", "13.0.4", "Lib"), PackageOperationProgress.Restoring);

		Assert.Equal(new[] { "Updating Newtonsoft.Json to 13.0.4 in Lib", "Restoring packages..." }, steps.Select(step => step.Text));
		Assert.Equal((1, 1), (steps[0].Number, steps[0].Count));
		Assert.Equal(new[] { false, true }, steps.Select(step => step.IsRestore));
		Assert.Equal("Updated Newtonsoft.Json to 13.0.4 in Lib", PackageOperationProgress.Result);
	}

	[Fact]
	public async Task SeveralChangesAreCounted()
	{
		await Run(
			() => { PackageOperationProgress.Expect(3); Change(PackageChange.Remove, "Serilog", null, "App")(); },
			() => { PackageOperationProgress.Expect(1); Change(PackageChange.Install, "Polly", "8.0.0", "App")(); },
			Change(PackageChange.Update, "Polly", "8.0.0", "Lib"));

		Assert.Equal(new[] { "Removing Serilog from App (1 of 3)", "Installing Polly 8.0.0 in App (2 of 3)", "Updating Polly to 8.0.0 in Lib (3 of 3)" },
			steps.Select(step => step.Text));
		Assert.Equal("Done. Packages changed: 2. Projects changed: 2.", PackageOperationProgress.Result);
	}

	[Fact]
	public async Task ARestoreShowsItsSecondsAndItsLastLine()
	{
		await Run(
			PackageOperationProgress.Restoring,
			() => PackageOperationProgress.RestoreOutput("Restored Lib.csproj (in 84 ms)."),
			PackageOperationProgress.Restoring); // of the next project: the same step

		Assert.Equal("Restoring packages... 0 s", steps[0].Describe(steps[0].Started));
		Assert.Equal("Restoring packages... 12 s: Restored Lib.csproj (in 84 ms).", steps[1].Describe(steps[0].Started + 12_345));
		Assert.Equal(steps[1], steps[2]);
		Assert.Equal("Restoring packages...", steps[2].Text);
		Assert.Equal("", PackageOperationProgress.Result);
	}

	/// <summary>With an empty packages folder a restore writes nothing for minutes: the packages come from its log, on another thread.</summary>
	[Fact]
	public async Task ARestoreCountsThePackagesThatItFetches()
	{
		Assert.Null(PackageOperationProgress.PackageFetched);
		await Run(
			PackageOperationProgress.Restoring,
			() => Fetch("Serilog 4.1.0"),
			() => Fetch("Newtonsoft.Json 13.0.4"),
			() => PackageOperationProgress.RestoreOutput("Restored Lib.csproj (in 84 ms)."));

		Assert.Equal("Restoring packages... 12 s: Newtonsoft.Json 13.0.4 (packages fetched: 2)", steps[2].Describe(steps[0].Started + 12_345));
		Assert.Equal("Restoring packages... 12 s: Restored Lib.csproj (in 84 ms).", steps[3].Describe(steps[0].Started + 12_345));

		static void Fetch(string package)
		{
			var fetched = PackageOperationProgress.PackageFetched!;
			var thread = new Thread(() => fetched(package));
			thread.Start();
			thread.Join();
		}
	}

	[Fact]
	public async Task AnOperationThatFailsHasNoResult()
	{
		await Run(Change(PackageChange.Install, "Polly", "8.0.0", "App"));
		Assert.NotEqual("", PackageOperationProgress.Result);

		Exception? error = await Run(Change(PackageChange.Install, "Serilog", "4.0.0", "App"), () => throw new IOException("The file is locked."));

		Assert.IsType<IOException>(error);
		Assert.Equal("", PackageOperationProgress.Result);
	}

	/// <summary>The dialog with the status line may be closed before the operation ends.</summary>
	[Fact]
	public async Task TheOutputHasTheResultButNotOfAFailure()
	{
		var output = new OutputLines();
		await RunLogged(Change(PackageChange.Update, "Polly", "8.0.0", "{Lib}"));
		await RunLogged(() => {
			Change(PackageChange.Update, "Polly", "8.0.0", "App")();
			Change(PackageChange.Update, "Serilog", "4.0.0", "App")();
		});
		await RunLogged(() => { Change(PackageChange.Install, "Polly", "8.0.0", "App")(); throw new IOException("The file is locked."); });
		await RunLogged(() => {
			PackageOperationGate.Cancel();
			throw new OperationCanceledException("Cancelled. Set back: App.");
		});

		Assert.Equal(new[] {
			"Info: Updated Polly to 8.0.0 in {Lib}",
			"Info: Done. Packages changed: 2. Projects changed: 1.",
			"Info: Cancelled. Set back: App.",
		}, output.Lines);

		Task RunLogged(Action work) =>
			Assert.IsAssignableFrom<Task>(PackageOperationGate.Run(work, _ => { }, logger: output)).WaitAsync(TimeSpan.FromSeconds(10));
	}

	sealed class OutputLines : ILogger
	{
		public List<string> Lines { get; } = new();
		public void Log(MessageLevel level, string message, params object[] args) => Lines.Add(level + ": " + string.Format(message, args));
		public FileConflictResolution ResolveFileConflict(string message) => FileConflictResolution.Ignore;
	}

	[Fact]
	public async Task WorkOutsideOfAnOperationReportsNothing()
	{
		await Run(Change(PackageChange.Install, "Polly", "8.0.0", "App"));
		PackageOperationStep? last = PackageOperationProgress.Step;

		PackageOperationProgress.Expect(5);
		Change(PackageChange.Install, "Serilog", "4.0.0", "App")();
		PackageOperationProgress.Restoring();
		PackageOperationProgress.RestoreOutput("Restored");

		Assert.Same(last, PackageOperationProgress.Step);
	}
}
