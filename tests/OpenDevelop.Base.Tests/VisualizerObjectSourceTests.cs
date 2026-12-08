using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.DebuggerVisualizers;
using OpenDevelop.Extensibility.ToolWindows;
using Xunit;

namespace OpenDevelop.Base.Tests;

// VisualizerObjectSourceType / VisualizerObjectSourceClient (VS's): a visualizer asks its object source in the program
// being debugged for data, through the host, to the debugger's channel for the value.
[Collection(ProcessWideStateCollection.Name)]
public class VisualizerObjectSourceTests
{
	public sealed class Shown
	{
		public string Data { get; set; } = "";
		public string Answer { get; set; } = "";
		public bool HasObjectSource { get; set; }
	}

	public sealed record Ask(string Question);

	[Contribution]
	public sealed class SourcedVisualizer : DebuggerVisualizerProvider
	{
		public override DebuggerVisualizerProviderConfiguration DebuggerVisualizerProviderConfiguration
			=> new("Sourced", "Sample.Box") { VisualizerObjectSourceType = new VisualizerObjectSourceType("Sample.BoxSource, Sample.ObjectSources") };

		public override async Task<RemoteUserControl> CreateVisualizerAsync(VisualizerTarget target, CancellationToken cancellationToken)
		{
			var shown = new Shown { HasObjectSource = target.ObjectSource != null && target.IsTargetReplaceable };
			if (target.ObjectSource is { } source) {
				shown.Data = await source.RequestDataAsync<string>(null, cancellationToken) ?? "";
				shown.Answer = await source.RequestDataAsync<Ask, string>(new Ask("why"), null, cancellationToken) ?? "";
				await source.ReplaceTargetObjectAsync(new Ask("new"), null, cancellationToken);
			}
			return new RemoteUserControl(shown, "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"{Binding Data}\" />");
		}
	}

	// The debugger's side for one value: GetData answers "box", a message is echoed back in JSON.
	sealed class FakeChannel : IVisualizerObjectSourceChannel
	{
		public readonly List<string?> Transfers = new();
		public readonly List<string> Replacements = new();

		public Task<byte[]> TransferAsync(byte[] message, CancellationToken cancellationToken)
		{
			string? text = message == null ? null : Encoding.UTF8.GetString(message);
			lock (Transfers)
				Transfers.Add(text);
			string answer = text == null ? "\"box\"" : System.Text.Json.JsonSerializer.Serialize("re:" + System.Text.Json.JsonSerializer.Deserialize<Ask>(text)!.Question);
			return Task.FromResult(Encoding.UTF8.GetBytes(answer));
		}

		public Task ReplaceAsync(byte[] message, CancellationToken cancellationToken)
		{
			lock (Replacements)
				Replacements.Add(Encoding.UTF8.GetString(message));
			return Task.CompletedTask;
		}
	}

	[Fact]
	public void Generator_NamesTheObjectSource()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(VisualizerObjectSourceTests).Assembly).Root!;
		var codon = Assert.Single(addIn.Descendants("DebuggerVisualizer"), e => (string?)e.Attribute("class") == typeof(SourcedVisualizer).FullName);
		Assert.Equal("Sample.BoxSource, Sample.ObjectSources", (string?)codon.Attribute("objectSource"));
		Assert.All(addIn.Descendants("DebuggerVisualizer").Where(e => e != codon), e => Assert.Null(e.Attribute("objectSource")));
	}

	[Fact]
	public void ObjectSourceType_NamesTheTypeAndItsAssembly()
	{
		Assert.Equal(typeof(Ask).FullName + ", " + typeof(Ask).Assembly.GetName().Name, new VisualizerObjectSourceType(typeof(Ask)).Type);
		Assert.Throws<ArgumentException>(() => new VisualizerObjectSourceType("NoAssembly"));
		Assert.Throws<ArgumentException>(() => new VisualizerObjectSourceType("Type,"));
		Assert.Throws<ArgumentNullException>(() => new VisualizerObjectSourceType((Type)null!));
	}

	public sealed class LoadCount
	{
		public int Loads { get; set; }
	}

	sealed class LoadCountingControl : RemoteUserControl
	{
		public LoadCountingControl(LoadCount count) : base(count, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />") { }

		public override Task ControlLoadedAsync(CancellationToken cancellationToken)
		{
			((LoadCount)DataContext).Loads++;
			return Task.CompletedTask;
		}
	}

	[Contribution]
	public sealed class LoadCountingVisualizer : DebuggerVisualizerProvider
	{
		public override DebuggerVisualizerProviderConfiguration DebuggerVisualizerProviderConfiguration => new("Counting", "Sample.Count");

		public override Task<RemoteUserControl> CreateVisualizerAsync(VisualizerTarget target, CancellationToken cancellationToken)
			=> Task.FromResult<RemoteUserControl>(new LoadCountingControl(new LoadCount()));
	}

	sealed class ThrowingControl : RemoteUserControl
	{
		public ThrowingControl() : base(new object(), "<Grid />") { }

		public override Task ControlLoadedAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("loaded");
	}

	[Fact]
	public async Task AControlLoadedFailure_FailsTheTask_OnlyOnce()
	{
		using var control = new ThrowingControl();
		Task first = OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.NotifyControlLoadedAsync(control);
		await Assert.ThrowsAsync<InvalidOperationException>(() => first);
		await OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.NotifyControlLoadedAsync(control);
	}

	[Fact]
	public async Task GetXamlAsync_IsTheControlsXaml()
	{
		using var control = new RemoteUserControl(new object(), "<Grid />");
		Assert.Equal(control.Xaml, await control.GetXamlAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	public void ATarget_NamesItsExpressionAndType_TheVSWay()
	{
		using var target = new VisualizerTarget("box.Inner", "Sample.Box", "{Box}");
		Assert.Equal(("box.Inner", "Sample.Box"), (target.OriginalVisualizedExpression, target.TargetTypeFullName));
		Assert.False(target.IsTargetReplaceable);
	}

	[Fact]
	public async Task ATarget_RaisesItsEvents_InOrder()
	{
		var target = new VisualizerTarget("x", "int", "1");
		var seen = new List<string>();
		target.StateChanged += (sender, state) => { Assert.Same(target, sender); seen.Add("state:" + state); return Task.CompletedTask; };
		target.VisualizedExpressionChanged += (_, expression) => { seen.Add("expr:" + expression); return Task.CompletedTask; };
		target.Changed += (_, _) => { seen.Add("changed"); return Task.CompletedTask; };
		await target.RaiseStateChangedAsync(VisualizerTargetStateNotification.Unavailable);
		await target.RaiseVisualizedExpressionChangedAsync("y");
		Assert.Equal(new[] { "state:Unavailable", "changed", "expr:y", "changed" }, seen);

		target.Dispose();
		await target.RaiseStateChangedAsync(VisualizerTargetStateNotification.Available);
		Assert.Equal(4, seen.Count);
	}

	[Fact]
	public async Task AnUnconnectedClient_Throws()
	{
		await Assert.ThrowsAsync<InvalidOperationException>(() => new VisualizerObjectSourceClient().RequestDataAsync(null, CancellationToken.None));
	}

	[Fact]
	public async Task InProcess_TheVisualizerReachesTheChannel()
	{
		var ct = TestContext.Current.CancellationToken;
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => null!, work => Task.Run(work), _ => { });
		var channel = new FakeChannel();
		int id = VisualizerObjectSources.Register(channel);
		try {
			using var session = await factory.CreateDebuggerVisualizerAsync(typeof(SourcedVisualizer), new VisualizerTarget("b", "Sample.Box", "{Box}"), id, ct);
			var shown = Assert.IsType<Shown>(session.DataContext);
			Assert.Equal(("box", "re:why", true), (shown.Data, shown.Answer, shown.HasObjectSource));
			Assert.Equal(new string?[] { null, "{\"Question\":\"why\"}" }, channel.Transfers);
			Assert.Equal(new[] { "{\"Question\":\"new\"}" }, channel.Replacements);
		} finally {
			VisualizerObjectSources.Unregister(id);
		}
		// In process, the session tells the target its state; after the session ends, nothing is raised.
		var target = new VisualizerTarget("b", "Sample.Box", "{Box}");
		var states = new List<VisualizerTargetStateNotification>();
		var raised = new TaskCompletionSource();
		target.StateChanged += (_, state) => { lock (states) { states.Add(state); if (states.Count == 2) raised.TrySetResult(); } return Task.CompletedTask; };
		var notified = await factory.CreateDebuggerVisualizerAsync(typeof(SourcedVisualizer), target, ct);
		notified.NotifyTarget(VisualizerTargetStateNotification.Unavailable);
		notified.NotifyTarget(VisualizerTargetStateNotification.Available);
		await raised.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
		Assert.Equal(new[] { VisualizerTargetStateNotification.Unavailable, VisualizerTargetStateNotification.Available }, states);
		notified.Dispose();
		notified.NotifyTarget(VisualizerTargetStateNotification.Unavailable);
		await Task.Delay(100, ct);
		Assert.Equal(2, states.Count);

		// In process, the first showing runs the control's ControlLoadedAsync once.
		using (var shownTwice = await factory.CreateDebuggerVisualizerAsync(typeof(LoadCountingVisualizer), new VisualizerTarget("b", "Sample.Box", "{Box}"), ct)) {
			shownTwice.SetVisible(true);
			shownTwice.SetVisible(false);
			shownTwice.SetVisible(true);
			Assert.Equal(1, Assert.IsType<LoadCount>(shownTwice.DataContext).Loads);
		}

		// Without an object source the target has none; a closed window's id is gone.
		using var plain = await factory.CreateDebuggerVisualizerAsync(typeof(SourcedVisualizer), new VisualizerTarget("b", "Sample.Box", "{Box}"), ct);
		Assert.False(Assert.IsType<Shown>(plain.DataContext).HasObjectSource);
		Assert.Throws<InvalidOperationException>(() => VisualizerObjectSources.Get(id));
	}
}
