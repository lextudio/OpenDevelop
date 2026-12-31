using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>An extension can show its tool window without taking the keyboard from the document.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ShowToolWindowTests : IDisposable
{
	public ShowToolWindowTests() => SD.InitializeForUnitTests();

	public void Dispose() => SD.TearDownForUnitTests();

	sealed class Pad : AbstractPadContent
	{
		public override object Control => null!;
	}

	[Theory]
	[InlineData(true, nameof(IWorkbench.ActivatePad))]
	[InlineData(false, nameof(IWorkbench.BringPadForward))]
	public async Task OnlyActivateGivesThePadTheKeyboard(bool activate, string expected)
	{
		var pad = new PadDescriptor(typeof(Pad), "Pad", "");
		var called = new List<string>();
		SD.Services.AddService(typeof(IWorkbench), FileChangeWatcherTests.Answering<IWorkbench>.Create((name, _) => {
			if (name == nameof(IWorkbench.GetPad))
				return pad;
			called.Add(name);
			return null;
		}));

		// There is no window: what is meant for its thread runs at once.
		SD.Services.AddService(typeof(IMessageLoop), FileChangeWatcherTests.Answering<IMessageLoop>.Create((_, arguments) => {
			if (arguments.FirstOrDefault() is not Delegate action)
				return null;
			action.DynamicInvoke();
			return Task.CompletedTask;
		}));

		await new SDExtensibilityHost().ShowToolWindowAsync(pad.Class, activate, TestContext.Current.CancellationToken);

		Assert.Equal([expected], called);
	}
}
