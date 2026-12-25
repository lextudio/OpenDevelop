using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.ILSpy.Processes;
using ICSharpCode.ILSpy.ViewModels;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What "Open from Running Process" finds in this test's own process.</summary>
public class OpenFromProcessTests
{
	[Fact]
	public async Task AProcess_GivesItsEntryAssemblyAndTheModulesChosen()
	{
		var token = TestContext.Current.CancellationToken;
		var explorer = new ProcessExplorer();
		var self = Assert.Single(await explorer.GetProcessesAsync(token), process => process.Pid == Environment.ProcessId);
		var own = typeof(OpenFromProcessTests).Assembly.Location;
		Assert.Contains(await explorer.GetModulesAsync(self, token), module => module.Path == own);

		// The dialog's model wants the context of a user interface.
		SynchronizationContext.SetSynchronizationContext(new Context());
		var model = new OpenFromProcessDialogViewModel(explorer);
		var chosen = new List<string[]>();
		model.CloseRequested += chosen.Add;
		model.FilterText = Environment.ProcessId.ToString();
		model.RefreshCommand.Execute(null);
		await Until(() => model.Processes.Any(row => row.Pid == Environment.ProcessId));
		Assert.False(model.AddEntryAssemblyCommand.CanExecute(null));
		model.SelectedProcess = model.Processes.First(row => row.Pid == Environment.ProcessId);
		await Until(() => model.AddEntryAssemblyCommand.CanExecute(null) && !model.IsLoadingModules);
		model.AddEntryAssemblyCommand.Execute(null);
		Assert.Equal([own], Assert.Single(chosen));

		model.SelectedModules.Add(model.Modules.First(row => row.Path == own));
		model.AddSelectedModulesCommand.Execute(null);
		Assert.Equal([own], chosen[1]);
		model.CancelAllOperations();

		async Task Until(Func<bool> done)
		{
			for (int i = 0; i < 300 && !done(); i++)
				await Task.Delay(100, token);
			Assert.True(done(), model.ErrorMessage);
		}
	}

	sealed class Context : SynchronizationContext
	{
		public override void Post(SendOrPostCallback d, object? state) => ThreadPool.QueueUserWorkItem(_ => {
			SetSynchronizationContext(this);
			d(state);
		});
	}
}
