using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>When the WPF design follows the source that is typed beside it.</summary>
public sealed class TypedSourceTests
{
	[Fact]
	public void OnlyAFaultOfTheDesignerReplacesTheDesign()
	{
		Assert.False(WpfViewContent.IsFromDesigner(Record.Exception(() => int.Parse("elsewhere in the IDE"))!));
		Assert.True(WpfViewContent.IsFromDesigner(Record.Exception(() => TypedSource.WhyNotShown(null!, 0))!));
		Assert.True(WpfViewContent.IsFromDesigner(Record.Exception(() => ICSharpCode.SharpDevelop.Designer.Presentation.DesignerStandardCommands.Flatten(null!).ToList())!));
	}

	[Fact]
	public async Task TheDesignIsAskedOnceTheKeysRest_AndAgainForWhatWasTypedMeanwhile()
	{
		// A timer of WPF needs a thread that runs its dispatcher.
		var ready = new TaskCompletionSource<Dispatcher>();
		var thread = new Thread(() => {
			ready.SetResult(Dispatcher.CurrentDispatcher);
			Dispatcher.Run();
		}) { IsBackground = true };
		if (OperatingSystem.IsWindows())
			thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		var dispatcher = await ready.Task;
		try {
			await (await dispatcher.InvokeAsync(TypeAsync));
		} finally {
			dispatcher.InvokeShutdown();
		}
	}

	static async Task TypeAsync()
	{
		var document = new TextDocument();
		var shown = new List<string>();
		var (firstShown, answer, all) = (new TaskCompletionSource(), new TaskCompletionSource(), new TaskCompletionSource());
		var refused = false;
		using var source = new TypedSource(async () => {
			shown.Add(document.Text);
			if (shown.Count == 1) {
				firstShown.SetResult();
				await answer.Task;
			} else if (!refused) {
				// Not possible now: it is asked again without another key.
				refused = true;
				return false;
			} else {
				all.TrySetResult();
			}
			return true;
		}, TimeSpan.FromMilliseconds(60));
		source.Watch(document);
		foreach (var key in "<Grid/>")
			document.Insert(document.TextLength, key.ToString());
		await firstShown.Task.WaitAsync(TimeSpan.FromSeconds(20));
		document.Insert(0, " ");
		await Task.Delay(200);
		Assert.Equal(["<Grid/>"], shown);
		answer.SetResult();
		await all.Task.WaitAsync(TimeSpan.FromSeconds(20));
		Assert.Equal(["<Grid/>", " <Grid/>", " <Grid/>"], shown);

		source.Dispose();
		document.Insert(0, " ");
		await Task.Delay(200);
		Assert.Equal(3, shown.Count);
	}

	[Theory]
	[InlineData("<Grid><Button Content=\"A\" /></Grid>", true)]
	// Declared for the whole project.
	[InlineData("<Grid x:Name=\"a\" />", true)]
	[InlineData("<Grid><But</Grid>", false)]
	[InlineData("<Grid><Button Content=</Grid>", false)]
	[InlineData("<Grid><Button></Grid>", false)]
	[InlineData("", false)]
	public void UnfinishedTagsAreKnownWithoutTheHost(string text, bool complete) => Assert.Equal(complete, TypedSource.WhyNotXml(text) == null);

	[Fact]
	public void ADesignWithAnErrorItDidNotHaveIsNotShown()
	{
		static DesignerSessionState State(bool accepted, params string[] severities)
		{
			var state = new DesignerSessionState { Accepted = accepted, Error = accepted ? null : "refused" };
			foreach (var severity in severities)
				state.Diagnostics.Add(new DesignerDiagnostic { Severity = severity, Message = severity });
			return state;
		}
		Assert.Equal("refused", TypedSource.WhyNotShown(State(false), 5));
		Assert.Equal("Error", TypedSource.WhyNotShown(State(true, "Error", "Warning"), 0));
		Assert.Null(TypedSource.WhyNotShown(State(true, "Error", "Warning"), 1));
		Assert.Null(TypedSource.WhyNotShown(State(true, "Warning"), 0));
	}
}
