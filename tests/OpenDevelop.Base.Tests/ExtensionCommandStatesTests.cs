using System.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a command reports about itself reaches the menus only when they have something to do.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ExtensionCommandStatesTests : IDisposable
{
	const string Command = "Tests.ReportingCommand";
	readonly SDExtensibilityHost host = new();
	readonly List<string> raised = new();

	public ExtensionCommandStatesTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IMessageLoop), FileChangeWatcherTests.Answering<IMessageLoop>.Create((name, arguments) => {
			if (name != "InvokeAsync")
				return null;
			((Action)arguments[0]!)();
			return Task.CompletedTask;
		}));
		ExtensionCommandStates.Changed += raised.Add;
	}

	public void Dispose()
	{
		ExtensionCommandStates.Changed -= raised.Add;
		foreach (CommandState state in Enum.GetValues<CommandState>())
			ExtensionCommandStates.Set(Command, state, null);
		SD.TearDownForUnitTests();
	}

	async Task<int> Report(CommandState state, bool? value)
	{
		int before = raised.Count;
		await host.SetCommandStateAsync(Command, state, value, CancellationToken.None);
		Assert.Equal(value, ExtensionCommandStates.Get(Command, state));
		return raised.Count - before;
	}

	[Theory]
	[InlineData(CommandState.Enabled)]
	[InlineData(CommandState.Visible)]
	public async Task AnUnchangedState_RaisesNoEvent(CommandState state)
	{
		Assert.Equal(0, await Report(state, null)); // none was set
		Assert.Equal(1, await Report(state, false));
		Assert.Equal(0, await Report(state, false));
		Assert.Equal(1, await Report(state, true));
		Assert.Equal(1, await Report(state, null));
		Assert.Equal(0, await Report(state, null));
	}

	[Fact]
	public async Task ACheckedState_AlwaysRaisesTheEvent()
	{
		Assert.Equal(1, await Report(CommandState.Checked, true));
		Assert.Equal(1, await Report(CommandState.Checked, true));
	}
}
