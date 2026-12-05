using System.ComponentModel;
using System.Threading;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Remoting;
using OpenDevelop.Extensibility.ToolWindows;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Phase 4 (Remote UI) without the UI: the data context mirror on the extension side, the IDE's RemoteObject that XAML
// binds to, and the factory's in-process path. ExtensionProcessHostTests covers the protocol against a real process.
public class ExtensionToolWindowTests
{
	public sealed class CounterData : NotifyPropertyChangedObject
	{
		int count;
		string name = "";

		public CounterData()
		{
			Increment = new AsyncCommand((parameter, _) => {
				Count += parameter is long step ? (int)step : 1;
				return Task.CompletedTask;
			});
		}

		public AsyncCommand Increment { get; }
		public object Ignored { get; } = new();

		public int Count {
			get => count;
			set => SetProperty(ref count, value);
		}

		public string Name {
			get => name;
			set {
				if (SetProperty(ref name, value))
					Count = value.Length;
			}
		}
	}

	[Contribution]
	public sealed class CounterToolWindow : ToolWindow
	{
		public static int Disposed;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Counter") { Placement = ToolWindowPlacement.Floating };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new CounterData(), "<StackPanel/>"));

		public override void Dispose() => Interlocked.Increment(ref Disposed);
	}

	[Fact]
	public async Task Mirror_CopiesValuesAndCommands_AppliesWrites_AndReportsOnlyTheExtensionsOwnChanges()
	{
		var data = new CounterData();
		var changes = new List<(string, object?)>();
		using var mirror = new DataContextMirror(data, (name, value) => changes.Add((name, value)));

		var content = mirror.Describe(7, "<Grid/>");
		Assert.Equal((7, "<Grid/>"), (content.Id, content.Xaml));
		Assert.Equal(new Dictionary<string, object?> { ["Count"] = 0, ["Name"] = "" }, content.Properties);
		Assert.Equal(new[] { "Increment" }, content.Commands);

		// A JSON number arrives as long; it is converted to the property's type.
		await mirror.InvokeCommandAsync("Increment", 2L, CancellationToken.None);
		Assert.Equal(2, data.Count);
		Assert.Equal(new[] { ("Count", (object?)2) }, changes);

		// The IDE's write is applied but not echoed; the change it causes is reported.
		changes.Clear();
		mirror.SetValue("Name", "abc");
		Assert.Equal("abc", data.Name);
		Assert.Equal(new[] { ("Count", (object?)3) }, changes);

		Assert.Throws<ArgumentException>(() => mirror.SetValue("Ignored", 1));
		await Assert.ThrowsAsync<ArgumentException>(() => mirror.InvokeCommandAsync("Missing", null, CancellationToken.None));
	}

	[Fact]
	public void RemoteObject_ExposesItsValuesToBindingThroughTypeDescriptor()
	{
		var remote = new RemoteDataContext.RemoteObject();
		typeof(RemoteDataContext.RemoteObject).GetMethod("Define", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
			.Invoke(remote, new object?[] { "Name", "a", true });
		var changed = new List<string?>();
		remote.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

		PropertyDescriptor descriptor = TypeDescriptor.GetProperties(remote)["Name"]!;
		Assert.NotNull(descriptor);
		Assert.Equal("a", descriptor.GetValue(remote));
		descriptor.SetValue(remote, "b");
		descriptor.SetValue(remote, "b");
		Assert.Equal("b", remote.Get("Name"));
		Assert.Equal(new[] { "Name" }, changed);
	}

	[Fact]
	public async Task Factory_CreatesAnInProcessToolWindow_AndDisposesItWithTheSession()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		Assert.True(ExtensionCommandFactory.IsToolWindow(typeof(CounterToolWindow)));
		Assert.False(ExtensionCommandFactory.IsToolWindow(typeof(string)));

		int before = Volatile.Read(ref CounterToolWindow.Disposed);
		var session = await factory.CreateToolWindowAsync(typeof(CounterToolWindow), CancellationToken.None);
		Assert.Equal("<StackPanel/>", session.Xaml);
		Assert.IsType<CounterData>(session.DataContext);
		session.Dispose();
		session.Dispose();
		Assert.Equal(before + 1, Volatile.Read(ref CounterToolWindow.Disposed));
	}

	sealed class NullHost : OpenDevelop.Extensibility.Hosting.IExtensibilityHost
	{
		public Task<bool> ShowPromptAsync(string message, OpenDevelop.Extensibility.Shell.PromptOptions options, CancellationToken cancellationToken) => Task.FromResult(true);
		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult("");
		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		public Task<OpenDevelop.Extensibility.Hosting.IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Editor.TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken) => Task.FromResult<OpenDevelop.Extensibility.Editor.TextViewSnapshot?>(null);
		public Task ApplyEditsAsync(IReadOnlyList<OpenDevelop.Extensibility.Hosting.DocumentEdit> edits, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken) => Task.FromResult<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?>(null);
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task UpdateWorkspaceAsync(IReadOnlyList<OpenDevelop.Extensibility.Workspaces.ProjectChange> changes, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken) => Task.CompletedTask;
		public void ReportError(Exception exception) { }
	}
}
