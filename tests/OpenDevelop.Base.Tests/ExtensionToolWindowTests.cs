using System.ComponentModel;
using System.Threading;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Remoting;
using OpenDevelop.Extensibility.ToolWindows;
using Xunit;
using CodeLensElement = OpenDevelop.Extensibility.Hosting.CodeLensElement;
using CodeLensMenuItem = OpenDevelop.Extensibility.Hosting.CodeLensMenuItem;
using CodeLensResult = OpenDevelop.Extensibility.Hosting.CodeLensResult;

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
		public static CounterToolWindow? Last;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Counter") { Placement = ToolWindowPlacement.Floating };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			Last = this;
			return Task.FromResult(new RemoteUserControl(new CounterData(), "<StackPanel/>"));
		}

		public override void Dispose() => Interlocked.Increment(ref Disposed);
	}

	// Placed in the document area: a DocumentWindow codon, not a pad (AddInManifestGeneratorTests).
	[Contribution]
	public sealed class ReportToolWindow : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration => new("Report") { Placement = ToolWindowPlacement.DocumentWell };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new CounterData(), "<StackPanel/>"));
	}

	public sealed class Child : NotifyPropertyChangedObject
	{
		string label = "a";

		public string Label {
			get => label;
			set => SetProperty(ref label, value);
		}
	}

	public sealed class GraphData : NotifyPropertyChangedObject
	{
		Child child = new();

		public Child Child {
			get => child;
			set => SetProperty(ref child, value);
		}

		public System.Collections.ObjectModel.ObservableCollection<object> Items { get; } = new() { "x", 1 };
		public Uri Link { get; } = new("https://example.invalid/");
	}

	internal sealed class RecordingSink : IDataContextChangeSink
	{
		public readonly List<(int Object, string Name, RemoteValue Value)> Properties = new();
		public readonly List<(int Collection, RemoteCollectionChange Change)> Collections = new();

		public void PropertyChanged(int objectId, string name, RemoteValue value) => Properties.Add((objectId, name, value));
		public void CollectionChanged(int collectionId, RemoteCollectionChange change) => Collections.Add((collectionId, change));
		public readonly List<(int Object, string Name, bool CanExecute)> Commands = new();
		public void CommandChanged(int objectId, string name, bool canExecute) => Commands.Add((objectId, name, canExecute));
	}

	[Fact]
	public async Task Mirror_CopiesValuesAndCommands_AppliesWrites_AndReportsOnlyTheExtensionsOwnChanges()
	{
		var data = new CounterData();
		var sink = new RecordingSink();
		using var mirror = new DataContextMirror(data, sink);

		var content = mirror.Describe(7, "<Grid/>");
		Assert.Equal((7, "<Grid/>"), (content.Id, content.Xaml));
		int root = content.Root.Id;
		Assert.Equal(new[] { "Count", "Ignored", "Name" }, content.Root.Properties.Keys.OrderBy(k => k));
		Assert.Equal(0, content.Root.Properties["Count"].Value);
		Assert.Equal(RemoteValue.ValueKind, content.Root.Properties["Ignored"].Kind); // an unsupported object goes as text
		Assert.Equal(new[] { "Increment" }, content.Root.Commands);

		// A JSON number arrives as long; it is converted to the property's type.
		await mirror.InvokeCommandAsync(root, "Increment", new RemoteValue { Value = 2L }, CancellationToken.None);
		Assert.Equal(2, data.Count);
		Assert.Equal(new[] { (root, "Count", (object?)2) }, sink.Properties.Select(p => (p.Object, p.Name, p.Value.Value)));

		// The IDE's write is applied but not echoed; the change it causes is reported.
		sink.Properties.Clear();
		mirror.SetValue(root, "Name", "abc");
		Assert.Equal("abc", data.Name);
		Assert.Equal(new[] { (root, "Count", (object?)3) }, sink.Properties.Select(p => (p.Object, p.Name, p.Value.Value)));

		Assert.Throws<ArgumentException>(() => mirror.SetValue(root, "Ignored", 1));
		Assert.Throws<ArgumentException>(() => mirror.SetValue(root + 100, "Name", "x"));
		await Assert.ThrowsAsync<ArgumentException>(() => mirror.InvokeCommandAsync(root, "Missing", null, CancellationToken.None));
	}

	[Fact]
	public void Mirror_DescribesNestedObjectsAndCollections_AndReportsTheirChanges()
	{
		var data = new GraphData();
		var sink = new RecordingSink();
		using var mirror = new DataContextMirror(data, sink);
		var root = mirror.Describe(1, "").Root;

		RemoteValue child = root.Properties["Child"];
		Assert.Equal(RemoteValue.ObjectKind, child.Kind);
		Assert.Equal("a", child.Object!.Properties["Label"].Value);
		RemoteValue items = root.Properties["Items"];
		Assert.Equal(RemoteValue.CollectionKind, items.Kind);
		Assert.Equal(new object?[] { "x", 1 }, items.Collection!.Items.Select(i => i.Value));
		Assert.Equal("https://example.invalid/", root.Properties["Link"].Value);

		// A nested object's change is reported against its own id, and it accepts the IDE's writes.
		data.Child.Label = "b";
		Assert.Equal((child.Object.Id, "Label", (object?)"b"), (sink.Properties[0].Object, sink.Properties[0].Name, sink.Properties[0].Value.Value));
		mirror.SetValue(child.Object.Id, "Label", "c");
		Assert.Equal("c", data.Child.Label);
		Assert.Single(sink.Properties);

		// Replacing the object sends a full description of the new one.
		data.Child = new Child { Label = "d" };
		RemoteValue replaced = sink.Properties[^1].Value;
		Assert.Equal((root.Id, "Child", RemoteValue.ObjectKind), (sink.Properties[^1].Object, sink.Properties[^1].Name, replaced.Kind));
		Assert.NotEqual(child.Object.Id, replaced.Object!.Id);
		Assert.Equal("d", replaced.Object.Properties["Label"].Value);

		// Collection changes keep their positions; a known object is sent by id only.
		int collection = items.Collection.Id;
		data.Items.Insert(1, "y");
		data.Items.RemoveAt(0);
		data.Items[0] = "z";
		data.Items.Move(0, 1);
		data.Items.Add(data.Child);
		data.Items.Clear();
		Assert.All(sink.Collections, c => Assert.Equal(collection, c.Collection));
		var changes = sink.Collections.Select(c => c.Change).ToArray();
		Assert.Equal(new[] { RemoteCollectionChange.Add, RemoteCollectionChange.Remove, RemoteCollectionChange.Replace, RemoteCollectionChange.Move, RemoteCollectionChange.Add, RemoteCollectionChange.Reset },
			changes.Select(c => c.Action));
		Assert.Equal((1, "y"), (changes[0].Index, changes[0].Items[0].Value));
		Assert.Equal((0, 1), (changes[1].Index, changes[1].Count));
		Assert.Equal((0, "z"), (changes[2].Index, changes[2].Items[0].Value));
		Assert.Equal((0, 1, 1), (changes[3].OldIndex, changes[3].Index, changes[3].Count));
		Assert.Equal(replaced.Object.Id, changes[4].Items[0].Object!.Id);
		Assert.Empty(changes[4].Items[0].Object!.Properties);
		Assert.Empty(changes[5].Items);
	}

	public sealed class ParameterData : NotifyPropertyChangedObject
	{
		public ParameterData() => Take = new AsyncCommand((parameter, _) => {
			Received.Add(parameter);
			return Task.CompletedTask;
		});

		public readonly List<object?> Received = new();
		public AsyncCommand Take { get; }
		public Child Child { get; } = new();
		public System.Collections.ObjectModel.ObservableCollection<string> Items { get; } = new();
	}

	const string Dictionary = """
		<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
			<x:String x:Key="Greeting">from a dictionary</x:String>
			<x:String x:Key="Own">overridden?</x:String>
		</ResourceDictionary>
		""";

	static string Resolve(string xaml, string key)
		=> (string)((System.Windows.FrameworkElement)System.Windows.Markup.XamlReader.Parse(xaml)).FindResource(key);

	// Dictionaries are merged into the XAML the IDE parses, whatever resources the control declares itself.
	[Xunit.UIFactAttribute]
	public void RemoteUserControl_MergesItsResourceDictionaries_IntoItsXaml()
	{
		const string bare = """<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><TextBlock Text="{StaticResource Greeting}"/></Grid>""";
		const string loose = """<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Grid.Resources><x:String x:Key="Own">own</x:String></Grid.Resources><TextBlock Text="{StaticResource Greeting}"/></Grid>""";
		const string explicitDictionary = """<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Grid.Resources><ResourceDictionary><x:String x:Key="Own">own</x:String></ResourceDictionary></Grid.Resources></Grid>""";

		using var plain = new RemoteUserControl(new object(), bare);
		Assert.Equal(bare, plain.Xaml); // nothing added: the XAML as given

		foreach (string xaml in new[] { bare, loose, explicitDictionary }) {
			using var control = new RemoteUserControl(new object(), xaml);
			control.ResourceDictionaries.AddXamlString(Dictionary);
			control.ResourceDictionaries.AddEmbeddedResource("Resources.RemoteDictionary.xml");
			Assert.Equal(2, control.ResourceDictionaries.Count);
			Assert.Equal("from a dictionary", Resolve(control.Xaml, "Greeting"));
			Assert.Equal("from the assembly", Resolve(control.Xaml, "Embedded"));
			if (xaml != bare)
				Assert.Equal("own", Resolve(control.Xaml, "Own")); // the control's own resource wins
		}

		using var checks = new RemoteUserControl(new object(), bare);
		Assert.Throws<ArgumentException>(() => checks.ResourceDictionaries.AddXamlString("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>"));
		Assert.Throws<ArgumentException>(() => checks.ResourceDictionaries.AddXamlString("<ResourceDictionary"));
		Assert.Throws<System.IO.FileNotFoundException>(() => checks.ResourceDictionaries.AddEmbeddedResource("Missing.xml"));
		Assert.Equal(0, checks.ResourceDictionaries.Count);
	}

	sealed class RangeData : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
	{
		public OpenDevelop.Extensibility.ToolWindows.ObservableList<string> Items { get; } = new(new[] { "a" });
	}

	// Each range operation is one change, carried to the IDE as one remote change with all its items.
	[Fact]
	public void ObservableList_ReportsEachRangeAsOneChange()
	{
		var data = new RangeData();
		var events = new List<System.Collections.Specialized.NotifyCollectionChangedEventArgs>();
		data.Items.CollectionChanged += (_, e) => events.Add(e);
		var sink = new RecordingSink();
		using var mirror = new DataContextMirror(data, sink);
		mirror.Describe(1, "");

		data.Items.AddRange(new[] { "b", "c" });
		data.Items.InsertRange(1, new List<string> { "x", "y" });
		data.Items.RemoveRange(0, 2);
		data.Items.AddRange(System.Array.Empty<string>());
		Assert.Equal(new[] { "y", "b", "c" }, data.Items);
		Assert.Equal(3, events.Count);
		Assert.Equal((1, 1, 2), (events[1].NewStartingIndex, events[2].OldStartingIndex + 1, events[2].OldItems!.Count));

		var changes = sink.Collections.Select(c => c.Change).ToArray();
		Assert.Equal(new[] { "add", "add", "remove" }, changes.Select(c => c.Action));
		Assert.Equal(new object?[] { "b", "c" }, changes[0].Items.Select(i => i.Value));
		Assert.Equal((1, 2), (changes[2].Index + 1, changes[2].Count));
		Assert.Throws<ArgumentOutOfRangeException>(() => data.Items.RemoveRange(2, 5));
		Assert.Throws<ArgumentOutOfRangeException>(() => data.Items.InsertRange(9, new[] { "z" }));
	}

	// A list's selected item: the IDE sets an object property to another object of the data context, by id.
	[Fact]
	public void Mirror_SetsAReferencePropertyToItsOwnObject_ByIdOrToNull()
	{
		var data = new GraphData();
		var sink = new RecordingSink();
		using var mirror = new DataContextMirror(data, sink);
		var root = mirror.Describe(1, "").Root;
		Assert.Equal(new[] { "Child" }, root.References); // Link has no setter; Items is a list

		var other = new Child { Label = "o" };
		data.Items.Add(other);
		int otherId = sink.Collections[^1].Change.Items[0].Object!.Id;
		sink.Properties.Clear();

		mirror.SetReference(root.Id, "Child", otherId);
		Assert.Same(other, data.Child);
		Assert.Empty(sink.Properties); // the IDE's own write is not echoed
		mirror.SetReference(root.Id, "Child", null);
		Assert.Null(data.Child);

		Assert.Throws<ArgumentException>(() => mirror.SetReference(root.Id, "Child", root.Id)); // GraphData is not a Child
		Assert.Throws<ArgumentException>(() => mirror.SetReference(root.Id, "Link", otherId)); // read-only
		Assert.Throws<ArgumentException>(() => mirror.SetReference(root.Id, "Child", otherId + 100)); // unknown object
	}

	[Fact]
	public async Task Mirror_PassesValuesAndItsOwnObjectsAsCommandParameters()
	{
		var data = new ParameterData();
		using var mirror = new DataContextMirror(data, new RecordingSink());
		var root = mirror.Describe(1, "").Root;
		int child = root.Properties["Child"].Object!.Id, items = root.Properties["Items"].Collection!.Id;

		await mirror.InvokeCommandAsync(root.Id, "Take", null, CancellationToken.None);
		await mirror.InvokeCommandAsync(root.Id, "Take", new RemoteValue { Value = "text" }, CancellationToken.None);
		await mirror.InvokeCommandAsync(root.Id, "Take", new RemoteValue { Kind = RemoteValue.ObjectKind, Object = new RemoteObjectDescription { Id = child } }, CancellationToken.None);
		await mirror.InvokeCommandAsync(root.Id, "Take", new RemoteValue { Kind = RemoteValue.CollectionKind, Collection = new RemoteCollectionDescription { Id = items } }, CancellationToken.None);
		Assert.Equal(4, data.Received.Count);
		Assert.Null(data.Received[0]);
		Assert.Equal("text", data.Received[1]);
		Assert.Same(data.Child, data.Received[2]);
		Assert.Same(data.Items, data.Received[3]);

		await Assert.ThrowsAsync<ArgumentException>(() => mirror.InvokeCommandAsync(root.Id, "Take",
			new RemoteValue { Kind = RemoteValue.ObjectKind, Object = new RemoteObjectDescription { Id = 999 } }, CancellationToken.None));
		Assert.Equal(4, data.Received.Count);
	}

	[Fact]
	public async Task AsyncCommand_RunsOnlyWhileItCanExecute_AndTheMirrorReportsOnlyThatState()
	{
		var data = new CounterData();
		System.Windows.Input.ICommand wpf = data.Increment;
		int raised = 0;
		data.Increment.CanExecuteChanged += (_, _) => raised++;
		var sink = new RecordingSink();
		using var mirror = new DataContextMirror(data, sink);
		var root = mirror.Describe(1, "").Root;
		Assert.Empty(root.DisabledCommands);
		var disabled = new CounterData();
		disabled.Increment.CanExecute = false;
		using (var other = new DataContextMirror(disabled, new RecordingSink()))
			Assert.Equal(new[] { "Increment" }, other.Describe(2, "").Root.DisabledCommands);

		data.Increment.CanExecute = false;
		data.Increment.CanExecute = false;
		Assert.Equal(1, raised);
		Assert.False(wpf.CanExecute(null));
		await data.Increment.ExecuteAsync(null, CancellationToken.None);
		Assert.Equal(0, data.Count); // a disabled command does not run

		data.Increment.CanExecute = true;
		await data.Increment.ExecuteAsync(null, CancellationToken.None);
		Assert.Equal(1, data.Count);
		Assert.True(wpf.CanExecute(null));
		// Running raised CanExecuteChanged twice more, but the state the extension set changed only twice.
		Assert.Equal(new[] { (root.Id, "Increment", false), (root.Id, "Increment", true) }, sink.Commands);

		mirror.Dispose();
		data.Increment.CanExecute = false;
		Assert.Equal(2, sink.Commands.Count);
	}

	[UIFact]
	public async Task AsyncCommand_EndsOnTheThreadThatStartedIt()
	{
		// A button asks CanExecute in the event; elsewhere that fails and the button stays disabled
		var threads = new List<int>();
		var command = new AsyncCommand(async (_, _) => await Task.Delay(20).ConfigureAwait(false));
		command.CanExecuteChanged += (_, _) => threads.Add(Environment.CurrentManagedThreadId);
		int started = Environment.CurrentManagedThreadId;
		await command.ExecuteAsync(null, CancellationToken.None);
		Assert.Equal(new[] { started, started }, threads);
	}

	[Fact]
	public void RemoteObject_ExposesItsValuesToBindingThroughTypeDescriptor()
	{
		var remote = (RemoteDataContext.RemoteObject)Activator.CreateInstance(typeof(RemoteDataContext.RemoteObject),
			System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { 5 }, null)!;
		var define = typeof(RemoteDataContext.RemoteObject).GetMethod("Define", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
		define.Invoke(remote, new object?[] { "Name", "a", true });
		define.Invoke(remote, new object?[] { "Child", new object(), false });
		var changed = new List<string?>();
		remote.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

		Assert.Equal(5, remote.Id);
		Assert.True(remote.IsWritable("Name"));
		Assert.False(remote.IsWritable("Child"));
		PropertyDescriptor descriptor = TypeDescriptor.GetProperties(remote)["Name"]!;
		Assert.NotNull(descriptor);
		Assert.True(TypeDescriptor.GetProperties(remote)["Child"]!.IsReadOnly);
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
		// Shell().GetToolWindow<T>() finds the live instance until the session closes it.
		CounterToolWindow window = Assert.IsType<CounterToolWindow>(CounterToolWindow.Last);
		Assert.Same(window, window.Extensibility.Shell().GetToolWindow<CounterToolWindow>());
		Assert.Null(window.Extensibility.Shell().GetToolWindow<LifecycleToolWindow>());
		session.Dispose();
		session.Dispose();
		Assert.Equal(before + 1, Volatile.Read(ref CounterToolWindow.Disposed));
		Assert.Null(window.Extensibility.Shell().GetToolWindow<CounterToolWindow>());
	}

	// Not a [Contribution]: the factory needs none, and the manifest tests list the contributed ones.
	public sealed class LifecycleToolWindow : ToolWindow
	{
		public readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new();

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Lifecycle");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new CounterData(), "<StackPanel/>"));

		public override async Task OnShowAsync(CancellationToken cancellationToken)
		{
			await Task.Delay(20, cancellationToken); // a slow handler must not let the hide overtake it
			Calls.Enqueue("show");
			Title = "Lifecycle (shown " + Calls.Count(c => c == "show") + ")";
		}

		public override Task OnHideAsync(CancellationToken cancellationToken)
		{
			Calls.Enqueue("hide");
			if (Calls.Count(c => c == "hide") == 2)
				throw new InvalidOperationException("hide failed");
			Title = "Lifecycle (hidden)";
			return Task.CompletedTask;
		}
	}

	[Fact]
	public async Task Factory_TellsAnInProcessToolWindowItsVisibility_InOrder_AndShowsTheTitleItSets()
	{
		var host = new NullHost();
		var factory = new ExtensionCommandFactory(host, _ => null!, work => Task.Run(work), _ => { });
		var session = await factory.CreateToolWindowAsync(typeof(LifecycleToolWindow), CancellationToken.None);
		Assert.Null(session.Title); // the configured title until the window sets another
		var titles = new System.Collections.Concurrent.ConcurrentQueue<string>();
		session.TitleChanged += (sender, e) => titles.Enqueue(((ToolWindowSession)sender!).Title);

		session.SetVisible(false); // never shown yet: not a hide
		session.SetVisible(true);
		session.SetVisible(true); // no change: not told again
		session.SetVisible(false);
		session.SetVisible(true);
		session.SetVisible(false); // its OnHideAsync throws: reported, and later calls still run
		session.SetVisible(true);
		for (int i = 0; i < 200 && titles.Count < 4; i++)
			await Task.Delay(25);
		Assert.Equal(new[] { "Lifecycle (shown 1)", "Lifecycle (hidden)", "Lifecycle (shown 2)", "Lifecycle (shown 3)" }, titles);
		Assert.Equal("Lifecycle (shown 3)", session.Title);
		Assert.Equal("hide failed", Assert.Single(host.Errors).Message);

		session.Dispose();
		session.SetVisible(false); // after Dispose: ignored
		await Task.Delay(100);
		Assert.Equal(4, titles.Count);
	}

	// A debugger visualizer (DebuggerVisualizerProvider): offered for its target types, its content made in process.
	[Contribution]
	public sealed class LengthVisualizer : OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProvider
	{
		public override OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration DebuggerVisualizerProviderConfiguration
			=> new("Length", "System.String", "System.Collections.Generic.List") { Style = OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerStyle.ModalDialog };

		public override Task<RemoteUserControl> CreateVisualizerAsync(OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget target, CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(target, "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"{Binding Value}\" />"));
	}

	[Theory]
	[InlineData("System.String", true)]
	[InlineData("System.Collections.Generic.List<int>", true)]
	[InlineData("System.Collections.Generic.List", true)]
	[InlineData("string", false)]
	[InlineData("System.StringBuilder", false)]
	[InlineData("", false)]
	public void DebuggerVisualizer_MatchesItsTargetTypes_AndTheirGenericInstances(string typeName, bool expected)
		=> Assert.Equal(expected, OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration.Matches(
			new[] { "System.String", "System.Collections.Generic.List" }, typeName));

	// VS's other constructors: a Type is named as the debugger reports it, and targets carry their display names.
	[Fact]
	public void DebuggerVisualizerConfiguration_TakesTypesAndTargets()
	{
		var byType = new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration("Lists", typeof(List<int>));
		Assert.Equal(new[] { "System.Collections.Generic.List" }, byType.TargetTypes);
		Assert.Equal(("Lists", "System.Collections.Generic.List"), (Assert.Single(byType.Targets).VisualizerDisplayName, byType.Targets[0].TargetType));
		Assert.Equal("System.Collections.Generic.Dictionary.KeyCollection",
			OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetType.NameOf(typeof(Dictionary<int, int>.KeyCollection)));

		var targets = new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration(
			new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetType("Text", typeof(string)),
			new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetType("Builder", "System.Text.StringBuilder"));
		Assert.Equal("Text", targets.VisualizerDisplayName);
		Assert.Equal(new[] { "System.String", "System.Text.StringBuilder" }, targets.TargetTypes);
		Assert.Equal("Builder", targets.Targets[1].VisualizerDisplayName);
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration(
			System.Array.Empty<OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetType>()));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetType("", "x"));
	}

	[Fact]
	public void MarginConfiguration_TakesItsContainer()
	{
		Assert.Equal(OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Left, new OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration().MarginContainer);
		Assert.Equal(OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Right,
			new OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration(OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Right).MarginContainer);
	}

	[Fact]
	public void DebuggerVisualizerConfiguration_RejectsMissingNamesAndTypes()
	{
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration("", "System.String"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration("V"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration("V", "a;b"));
	}

	[Fact]
	public void SystemColors_ResolveByTheirGetSysColorIndex()
	{
		Assert.Equal(System.Windows.SystemColors.HighlightColor, ExtensionTextViewTagger.ToColor(OpenDevelop.Extensibility.Editor.UIColor.SysColors.COLOR_HIGHLIGHT));
		Assert.Equal(System.Windows.SystemColors.ControlTextColor, ExtensionTextViewTagger.ToColor(OpenDevelop.Extensibility.Editor.UIColor.SysColors.COLOR_BTNTEXT));
		Assert.Null(ExtensionTextViewTagger.ToColor(OpenDevelop.Extensibility.Editor.UIColor.SysColor(25))); // no WPF color for it
		Assert.True(OpenDevelop.Extensibility.Editor.UIColor.SysColors.COLOR_WINDOW.TryGetSysColor(out uint index));
		Assert.Equal(5u, index);
		Assert.False(OpenDevelop.Extensibility.Editor.UIColor.Rgb(1, 2, 3).TryGetSysColor(out _));
	}

	[Fact]
	public void Manifest_ListsDebuggerVisualizers_WhereTheDebuggerReadsThem()
	{
		Assert.Equal(ExtensionDebuggerVisualizer.DebuggerVisualizersPath, OpenDevelop.Extensibility.Build.AddInManifestGenerator.DebuggerVisualizersPath);
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == ExtensionDebuggerVisualizer.DebuggerVisualizersPath);
		// Other tests in this assembly declare visualizers too (VisualizerObjectSourceTests); this one is LengthVisualizer's.
		var codon = Assert.Single(path.Elements("DebuggerVisualizer"), c => (string?)c.Attribute("class") == typeof(LengthVisualizer).FullName);
		Assert.Equal((typeof(LengthVisualizer).FullName, "Length", "System.String;System.Collections.Generic.List"),
			((string?)codon.Attribute("class"), (string?)codon.Attribute("label"), (string?)codon.Attribute("targetTypes")));
		Assert.Equal("ModalDialog", (string?)codon.Attribute("style"));
		Assert.Equal(OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerStyle.ToolWindow, new OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration("V", "T").Style);
	}

	[Fact]
	public async Task DebuggerVisualizer_CreatesItsContent_InProcess()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		using var session = await factory.CreateDebuggerVisualizerAsync(typeof(LengthVisualizer),
			new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget("s", "System.String", "abc"), TestContext.Current.CancellationToken);
		Assert.Equal("abc", Assert.IsType<OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget>(session.DataContext).Value);
		Assert.Contains("{Binding Value}", session.Xaml);
		await Assert.ThrowsAsync<ArgumentException>(() => factory.CreateDebuggerVisualizerAsync(typeof(CounterToolWindow),
			new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget("s", "t", "v"), TestContext.Current.CancellationToken));
	}

	// A text view margin provider (ITextViewMarginProvider in VS): a TextEditorExtension codon marked with its container.
	[Contribution]
	public sealed class PathMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider
	{
		public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new() {
			AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.md")],
			Before = [OpenDevelop.Extensibility.Editor.MarginPlacement.FromTextViewMarginProvider<ListeningMargin>(), "Other.Margin"],
			GridCellLength = 24.5, GridUnitType = OpenDevelop.Extensibility.Editor.TextViewMarginGridUnitType.Pixel,
		};

		public override Task<RemoteUserControl> CreateVisualElementAsync(OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(textView, "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"{Binding FilePath}\" />"));
	}

	[Contribution]
	public sealed class StarMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider
	{
		public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new(OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom) {
			AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.star")],
			GridCellLength = 2.5, GridUnitType = OpenDevelop.Extensibility.Editor.TextViewMarginGridUnitType.Star,
		};

		public override Task<RemoteUserControl> CreateVisualElementAsync(OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(textView, "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />"));
	}

	[Fact]
	public void Manifest_WritesAStarMarginsWeight()
	{
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var codon = Assert.Single(addIn.Descendants("TextEditorExtension"), c => (string?)c.Attribute("class") == typeof(StarMargin).FullName);
		Assert.Equal(("Bottom", "2.5", (string?)null), ((string?)codon.Attribute("margin"), (string?)codon.Attribute("marginStar"), (string?)codon.Attribute("marginLength")));
	}

	[Fact]
	public void Manifest_ListsATextViewMargin_AsAMarkedTextEditorExtension()
	{
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var codon = Assert.Single(addIn.Descendants("TextEditorExtension"), c => (string?)c.Attribute("class") == typeof(PathMargin).FullName);
		Assert.Equal(("Left", ""), ((string?)codon.Attribute("margin"), (string?)codon.Attribute("extensions")));
		Assert.Equal((typeof(ListeningMargin).FullName + ";Other.Margin", (string?)null), ((string?)codon.Attribute("marginBefore"), (string?)codon.Attribute("marginAfter")));
		Assert.Equal("24.5", (string?)codon.Attribute("marginLength"));
		Assert.True(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), (string)codon.Attribute("fileNamePattern")!, "/docs/README.md"));
		Assert.False(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), (string)codon.Attribute("fileNamePattern")!, "/src/a.cs"));
	}

	// TextViewMarginGridUnitType (VS's GridCellLength): a Pixel margin has a fixed width in every container (margins sit
	// side by side, as VS's grid cells); Star margins of a Top or Bottom row share the width the others leave.
	[Xunit.UIFactAttribute]
	public void TextViewMargins_TakeTheirPixelLength_AcrossTheirContainer()
	{
		var side = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(side, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Right, 30);
		Assert.Equal((30.0, double.NaN), (side.Width, side.Height));
		var bottom = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(bottom, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom, 12);
		Assert.Equal((12.0, double.NaN), (bottom.Width, bottom.Height));
		var auto = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(auto, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Left, null);
		Assert.True(double.IsNaN(auto.Width));

		var row = new ICSharpCode.SharpDevelop.Extensibility.MarginRowPanel();
		var fixedCell = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(fixedCell, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom, 40);
		var one = new System.Windows.Controls.Border();
		var three = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(one, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom, null, 1);
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(three, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom, null, 3);
		row.Children.Add(fixedCell);
		row.Children.Add(one);
		row.Children.Add(three);
		row.Measure(new System.Windows.Size(240, 20));
		row.Arrange(new System.Windows.Rect(0, 0, 240, 20));
		Assert.Equal((40.0, 50.0, 150.0), (fixedCell.RenderSize.Width, one.RenderSize.Width, three.RenderSize.Width));
		// A side container's Star margin sizes to its content.
		var sideStar = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.ApplyLength(sideStar, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Right, null, 2);
		Assert.Equal(0.0, ICSharpCode.SharpDevelop.Extensibility.MarginRowPanel.GetStar(sideStar));
	}

	[Fact]
	public void TextViewMargins_AreOrderedByTheirBeforeAndAfterNames()
	{
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin Margin(Type type, string[]? before = null, string[]? after = null)
			=> new(type, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Left) { Before = before ?? Array.Empty<string>(), After = after ?? Array.Empty<string>() };
		var a = Margin(typeof(PathMargin));
		var b = Margin(typeof(ListeningMargin), before: [typeof(PathMargin).FullName!, "Unknown"]);
		var c = Margin(typeof(CounterToolWindow), after: [typeof(PathMargin).FullName!]);
		Assert.Equal(new[] { b, a, c }, ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.Order([c, a, b]));
		// A cycle keeps the given order.
		var d = Margin(typeof(PathMargin), before: [typeof(ListeningMargin).FullName!]);
		var e = Margin(typeof(ListeningMargin), before: [typeof(PathMargin).FullName!]);
		Assert.Equal(new[] { e, d }, ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.Order([e, d]));
	}

	// VS's MarginPlacement.KnownValues: an extension margin goes before or after one of the editor's own margins, which
	// keep their order; an unconstrained one keeps its place.
	[Xunit.UIFactAttribute]
	public void TextViewMargins_AreOrderedAgainstTheEditorsOwnMargins()
	{
		static System.Windows.UIElement Margin(Type type, string[]? before = null, string[]? after = null)
			=> new System.Windows.Controls.Border {
				Tag = new ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin(type, OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Left) {
					Before = before ?? Array.Empty<string>(), After = after ?? Array.Empty<string>(),
				},
			};
		var glyph = new System.Windows.Controls.Border();
		ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.SetMarginName(glyph, OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.Glyph);
		var lineNumbers = new ICSharpCode.AvalonEdit.Editing.LineNumberMargin();
		var folding = new ICSharpCode.AvalonEdit.Folding.FoldingMargin();
		var other = new System.Windows.Controls.Border(); // a margin with no name
		var beforeGlyph = Margin(typeof(PathMargin), before: [OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.Glyph]);
		var afterLines = Margin(typeof(ListeningMargin), after: [OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.LineNumber],
			before: [OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.Outlining]);
		var free = Margin(typeof(CounterToolWindow));
		Assert.Equal("LineNumber", ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.BuiltInName(lineNumbers));
		Assert.Equal("Outlining", ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.BuiltInName(folding));
		Assert.Null(ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.BuiltInName(other));
		Assert.Equal(new[] { beforeGlyph, glyph, lineNumbers, other, afterLines, folding, free },
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.Arrange([glyph, lineNumbers, other, folding, beforeGlyph, afterLines, free]));
		// The editor's own margins never move against each other: a constraint that would need it is a cycle.
		var between = Margin(typeof(PathMargin), after: [OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.Outlining],
			before: [OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.LineNumber]);
		var given = new[] { lineNumbers, folding, between };
		Assert.Equal(given, ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.Arrange(given));
	}

	[Fact]
	public async Task TextViewMargin_CreatesItsContent_InProcess()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		using var session = await factory.CreateTextViewMarginAsync(typeof(PathMargin),
			new OpenDevelop.Extensibility.Editor.TextViewMarginTarget("/docs/README.md"), TestContext.Current.CancellationToken);
		Assert.Equal("/docs/README.md", Assert.IsType<OpenDevelop.Extensibility.Editor.TextViewMarginTarget>(session.DataContext).FilePath);
		await Assert.ThrowsAsync<ArgumentException>(() => factory.CreateTextViewMarginAsync(typeof(CounterToolWindow),
			new OpenDevelop.Extensibility.Editor.TextViewMarginTarget("x"), TestContext.Current.CancellationToken));
	}

	// A margin provider that is also a text view listener, as VS's WordCountMargin sample: not a [Contribution] (the
	// manifest tests list the contributed ones); the factory needs none.
	public sealed class ListeningMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider, OpenDevelop.Extensibility.Editor.ITextViewChangedListener
	{
		public static int Created;
		public int Initialized;
		public readonly List<string> Margins = new();
		public readonly TaskCompletionSource<string> Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public ListeningMargin() => Interlocked.Increment(ref Created);

		public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new();

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref Initialized);
			return Task.CompletedTask;
		}

		public override Task<RemoteUserControl> CreateVisualElementAsync(OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
		{
			lock (Margins) Margins.Add(textView.FilePath);
			return Task.FromResult(new RemoteUserControl(this, "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />"));
		}

		public Task TextViewChangedAsync(OpenDevelop.Extensibility.Editor.TextViewChangedArgs e, CancellationToken cancellationToken)
		{
			Changed.TrySetResult(e.FilePath);
			return Task.CompletedTask;
		}
	}

	[Fact]
	public async Task MarginsAndTheListener_OfOneProviderType_ShareOneInstance_InProcess()
	{
		var ct = TestContext.Current.CancellationToken;
		var host = new NullHost();
		var factory = new ExtensionCommandFactory(host, _ => null!, work => Task.Run(work), _ => { });
		int before = Volatile.Read(ref ListeningMargin.Created);
		using var first = await factory.CreateTextViewMarginAsync(typeof(ListeningMargin), new OpenDevelop.Extensibility.Editor.TextViewMarginTarget("/a.cs"), ct);
		using var second = await factory.CreateTextViewMarginAsync(typeof(ListeningMargin), new OpenDevelop.Extensibility.Editor.TextViewMarginTarget("/b.cs"), ct);
		await factory.ActivateTextViewListenerAsync(typeof(ListeningMargin), ct);
		var margin = Assert.IsType<ListeningMargin>(first.DataContext);
		Assert.Same(margin, second.DataContext);
		Assert.Equal(1, Volatile.Read(ref ListeningMargin.Created) - before);
		Assert.Equal(1, margin.Initialized);
		Assert.Equal(new[] { "/a.cs", "/b.cs" }, margin.Margins);
		// The listener role of that instance hears about the views' edits.
		host.TextViews["/a.cs"] = true;
		host.TextSink!("/a.cs");
		Assert.Equal("/a.cs", await margin.Changed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
	}

	// A tagger provider (ITextViewTaggerProvider in VS): a TextEditorExtension codon marked tagger="true".
	[Contribution]
	public sealed class WordTagger : OpenDevelop.Extensibility.Editor.TextViewTaggerProvider
	{
		public static int Created;

		public WordTagger() => Interlocked.Increment(ref Created);

		public override OpenDevelop.Extensibility.Editor.TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new() {
			AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.txt")],
		};

		public override Task<IReadOnlyList<OpenDevelop.Extensibility.Editor.TextMarkerTag>> GetTagsAsync(OpenDevelop.Extensibility.Editor.TextViewTaggerTarget textView, CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<OpenDevelop.Extensibility.Editor.TextMarkerTag>>(new[] {
				new OpenDevelop.Extensibility.Editor.TextMarkerTag(new OpenDevelop.Extensibility.Editor.TextRange(0, textView.Text.Length), OpenDevelop.Extensibility.Editor.TextMarkerKind.Error, textView.FilePath),
			});
	}

	[Fact]
	public void Manifest_ListsATagger_AsAMarkedTextEditorExtension()
	{
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var codon = Assert.Single(addIn.Descendants("TextEditorExtension"), c => (string?)c.Attribute("class") == typeof(WordTagger).FullName);
		Assert.Equal(("true", (string?)null), ((string?)codon.Attribute("tagger"), (string?)codon.Attribute("margin")));
		Assert.True(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), (string)codon.Attribute("fileNamePattern")!, "/a/notes.txt"));
	}

	[Fact]
	public async Task Tagger_GivesItsTags_InProcess_FromOneInstance()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		int before = Volatile.Read(ref WordTagger.Created);
		var ct = TestContext.Current.CancellationToken;
		var tags = await factory.GetTextViewTagsAsync(typeof(WordTagger), new OpenDevelop.Extensibility.Editor.TextViewTaggerTarget("/a/notes.txt", "hello"), ct);
		var tag = Assert.Single(tags);
		Assert.Equal((0, 5, OpenDevelop.Extensibility.Editor.TextMarkerKind.Error, "/a/notes.txt"), (tag.Range.Start, tag.Range.Length, tag.Kind, tag.ToolTip));
		await factory.GetTextViewTagsAsync(typeof(WordTagger), new OpenDevelop.Extensibility.Editor.TextViewTaggerTarget("/a/notes.txt", "hi"), ct);
		Assert.Equal(before + 1, Volatile.Read(ref WordTagger.Created));
		await Assert.ThrowsAsync<ArgumentException>(() => factory.GetTextViewTagsAsync(typeof(CounterToolWindow),
			new OpenDevelop.Extensibility.Editor.TextViewTaggerTarget("x", ""), ct));
	}

	[Contribution]
	public sealed class HashCompletion : OpenDevelop.Extensibility.Editor.CompletionSource
	{
		public override OpenDevelop.Extensibility.Editor.CompletionSourceConfiguration CompletionSourceConfiguration => new() {
			AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.hash")],
			TriggerCharacters = "#\"",
			TriggersOnWords = true,
		};

		public override Task<OpenDevelop.Extensibility.Editor.CompletionList?> GetCompletionsAsync(OpenDevelop.Extensibility.Editor.CompletionRequest request, CancellationToken cancellationToken)
			=> Task.FromResult<OpenDevelop.Extensibility.Editor.CompletionList?>(new([new("one"), new("two")]) {
				// Position 1 asks for a range that does not hold it.
				ApplicableTo = request.Position == 1 ? new OpenDevelop.Extensibility.Editor.TextRange(2, 0) : null,
			});
	}

	[Contribution]
	public sealed class HashInfo : OpenDevelop.Extensibility.Editor.QuickInfoSource
	{
		public override OpenDevelop.Extensibility.Editor.QuickInfoSourceConfiguration QuickInfoSourceConfiguration => new() {
			AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.hash")],
		};

		public override Task<string?> GetQuickInfoAsync(OpenDevelop.Extensibility.Editor.TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
			=> Task.FromResult<string?>(document.FilePath + ":" + position);
	}

	[Contribution]
	public sealed class HashGhost : OpenDevelop.Extensibility.Editor.InlineCompletionSource
	{
		public override OpenDevelop.Extensibility.Editor.InlineCompletionSourceConfiguration InlineCompletionSourceConfiguration => new("Hash ghost") {
			AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.hash")],
		};

		public override Task<string?> GetInlineCompletionAsync(OpenDevelop.Extensibility.Editor.TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
			=> Task.FromResult<string?>(position == document.Length ? "#done" : null);
	}

	// An inline completion source is an InlineCompletionSource codon with its display name, for the editor's ghost text.
	[Fact]
	public void Manifest_ListsAnInlineCompletionSource()
	{
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var ghost = Assert.Single(addIn.Descendants("InlineCompletionSource"), c => (string?)c.Attribute("class") == typeof(HashGhost).FullName);
		Assert.Equal((OpenDevelop.Extensibility.Build.AddInManifestGenerator.InlineCompletionSourcesPath, "Hash ghost", typeof(HashGhost).FullName),
			((string?)ghost.Parent!.Attribute("name"), (string?)ghost.Attribute("displayName"), (string?)ghost.Attribute("id")));
		Assert.Equal(ICSharpCode.SharpDevelop.Extensibility.ExtensionInlineCompletionSource.AddInPath, OpenDevelop.Extensibility.Build.AddInManifestGenerator.InlineCompletionSourcesPath);
		Assert.True(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), (string)ghost.Attribute("fileNamePattern")!, "/a/b.hash"));
		Assert.False(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), (string)ghost.Attribute("fileNamePattern")!, "/a/b.cs"));
	}

	[Fact]
	public async Task InlineCompletion_Answers_InProcess()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		var ct = TestContext.Current.CancellationToken;
		var document = new OpenDevelop.Extensibility.Editor.TextDocumentSnapshot("/a/b.hash", "x #");
		Assert.Equal("#done", await factory.GetInlineCompletionAsync(typeof(HashGhost), document, 3, ct));
		Assert.Null(await factory.GetInlineCompletionAsync(typeof(HashGhost), document, 1, ct));
		await Assert.ThrowsAsync<ArgumentException>(() => factory.GetInlineCompletionAsync(typeof(HashInfo), document, 3, ct));
	}

	// A completion source is a marked CodeCompletionBinding codon; a quick info source comes before the language's tooltips.
	[Fact]
	public void Manifest_ListsACompletionSource_AndAQuickInfoSource()
	{
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var completion = Assert.Single(addIn.Descendants("CodeCompletionBinding"), c => (string?)c.Attribute("class") == typeof(HashCompletion).FullName);
		Assert.Equal(("true", "#\"", "true"), ((string?)completion.Attribute("completionSource"), (string?)completion.Attribute("triggerCharacters"), (string?)completion.Attribute("triggersOnWords")));
		Assert.Equal(OpenDevelop.Extensibility.Build.AddInManifestGenerator.CodeCompletionPath, (string?)completion.Parent!.Attribute("name"));
		var info = Assert.Single(addIn.Descendants("QuickInfoSource"), c => (string?)c.Attribute("class") == typeof(HashInfo).FullName);
		Assert.Equal((OpenDevelop.Extensibility.Build.AddInManifestGenerator.TextEditorToolTipsPath, "LanguageToolTips"),
			((string?)info.Parent!.Attribute("name"), (string?)info.Attribute("insertbefore")));
		Assert.True(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), (string)info.Attribute("fileNamePattern")!, "/a/b.hash"));
	}

	[Fact]
	public async Task CompletionAndQuickInfo_Answer_InProcess()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		var ct = TestContext.Current.CancellationToken;
		var document = new OpenDevelop.Extensibility.Editor.TextDocumentSnapshot("/a/b.hash", "x #");
		var list = await factory.GetCompletionsAsync(typeof(HashCompletion), new(document, 3, '#'), ct);
		Assert.Equal((3, 0, "one,two"), (list.Start, list.Length, string.Join(",", list.Items.Select(i => i.InsertText))));
		Assert.Equal("two", await factory.GetCompletionInsertTextAsync(typeof(HashCompletion), list.ListId, 1, ct));
		await Assert.ThrowsAsync<InvalidOperationException>(() => factory.GetCompletionsAsync(typeof(HashCompletion), new(document, 1), ct));
		Assert.Equal("/a/b.hash:2", await factory.GetQuickInfoAsync(typeof(HashInfo), document, 2, ct));
		await Assert.ThrowsAsync<ArgumentException>(() => factory.GetQuickInfoAsync(typeof(HashCompletion), document, 2, ct));
	}

	// A CodeLens provider (ICodeLensProvider in VS): a TextEditorExtension codon marked codeLens="true" with its priority.
	[Contribution]
	public sealed class LengthCodeLensProvider : ExtensionPart, OpenDevelop.Extensibility.Editor.ICodeLensProvider, OpenDevelop.Extensibility.Editor.ITextViewExtensionConfigurationProvider
	{
		public static int Created;

		public LengthCodeLensProvider() => Interlocked.Increment(ref Created);

		public OpenDevelop.Extensibility.Editor.CodeLensProviderConfiguration CodeLensProviderConfiguration => new("Length") { Priority = 5, CreateWhenVisible = true };

		public OpenDevelop.Extensibility.Editor.TextViewExtensionConfiguration TextViewExtensionConfiguration => new(".txt");

		public Task<OpenDevelop.Extensibility.Editor.CodeLens?> TryCreateCodeLensAsync(OpenDevelop.Extensibility.Editor.CodeElement codeElement, OpenDevelop.Extensibility.Editor.CodeElementContext codeElementContext, CancellationToken cancellationToken)
			=> Task.FromResult<OpenDevelop.Extensibility.Editor.CodeLens?>(new LengthLens());

		sealed class LengthLens : OpenDevelop.Extensibility.Editor.InvokableCodeLens
		{
			public override Task<OpenDevelop.Extensibility.Editor.CodeLensLabel> GetLabelAsync(OpenDevelop.Extensibility.Editor.CodeElementContext codeElementContext, CancellationToken cancellationToken)
				=> Task.FromResult(new OpenDevelop.Extensibility.Editor.CodeLensLabel { Text = codeElementContext.Range.Length + " chars" });

			public override Task ExecuteAsync(OpenDevelop.Extensibility.Editor.CodeElementContext codeElementContext, OpenDevelop.Extensibility.Commands.IClientContext clientContext, CancellationToken cancellationToken) => Task.CompletedTask;
		}
	}

	[Fact]
	public void Manifest_ListsACodeLensProvider_AsAMarkedTextEditorExtension()
	{
		var addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExtensionToolWindowTests).Assembly).Root!;
		var codon = Assert.Single(addIn.Descendants("TextEditorExtension"), c => (string?)c.Attribute("class") == typeof(LengthCodeLensProvider).FullName);
		Assert.Equal(("true", "5", ".txt", (string?)null), ((string?)codon.Attribute("codeLens"), (string?)codon.Attribute("priority"), (string?)codon.Attribute("extensions"), (string?)codon.Attribute("tagger")));
		Assert.Equal("true", (string?)codon.Attribute("createWhenVisible"));
	}

	[Fact]
	public async Task CodeLensProvider_GivesLenses_InProcess_FromOneInstance_AndRunsThem()
	{
		var factory = new ExtensionCommandFactory(new NullHost(), _ => null!, work => Task.Run(work), _ => { });
		int before = Volatile.Read(ref LengthCodeLensProvider.Created);
		var ct = TestContext.Current.CancellationToken;
		var elements = new[] { new CodeLensElement("Method", "M", "C.M", new OpenDevelop.Extensibility.Editor.TextRange(1, 3)) };
		var lens = Assert.Single(await factory.ProvideCodeLensesAsync(typeof(LengthCodeLensProvider), "/a/notes.txt", "hello", elements, ct));
		Assert.Equal((0, "3 chars", true), (lens.ElementIndex, lens.Text, lens.Invokable));
		Assert.True(await factory.ExecuteCodeLensAsync(typeof(LengthCodeLensProvider), lens.LensId, ct));
		await factory.ReleaseCodeLensesAsync(typeof(LengthCodeLensProvider), "/a/notes.txt");
		Assert.False(await factory.ExecuteCodeLensAsync(typeof(LengthCodeLensProvider), lens.LensId, ct));
		await factory.ProvideCodeLensesAsync(typeof(LengthCodeLensProvider), "/a/notes.txt", "hi", elements.Take(0).ToArray(), ct);
		Assert.Equal(before + 1, Volatile.Read(ref LengthCodeLensProvider.Created));
		await Assert.ThrowsAsync<ArgumentException>(() => factory.ProvideCodeLensesAsync(typeof(WordTagger), "x", "", elements, ct));
	}

	[Fact]
	public void CodeLensAdapter_MapsAnchorsToElements_AndLensesToOpenLensItems()
	{
		var adapter = new ExtensionCodeLensProvider(typeof(LengthCodeLensProvider), 5);
		var document = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId("/a/notes.txt", "net11.0");
		// Lines of 10 characters: line L, column C is offset (L - 1) * 10 + C - 1.
		var context = new ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensDocumentContext(document, "/a/notes.txt", 0, p => (p.Line - 1) * 10 + p.Column - 1);
		var span = new ICSharpCode.SharpDevelop.LanguageServices.TextSpan(new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(2, 3), new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(4, 1));
		var anchors = new[] {
			new ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchor("a1", document, new(span), ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchorKind.Method, "M", "C.M", 0,
				Properties: new Dictionary<string, string> { ["k"] = "v" }, ProjectGuid: new Guid("0a0b0c0d-0000-0000-0000-000000000001")),
			new ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchor("a2", document, new(span), ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchorKind.Type, null, null, 0),
		};
		var first = ExtensionCodeLensProvider.ToElement(context, anchors[0], 100);
		Assert.Equal(new CodeLensElement("Method", "M", "C.M", new OpenDevelop.Extensibility.Editor.TextRange(12, 18)), first with { Properties = null, ProjectGuid = null });
		Assert.Equal(new Guid("0a0b0c0d-0000-0000-0000-000000000001"), first.ProjectGuid);
		Assert.Equal(new Dictionary<string, string> { ["k"] = "v" }, first.Properties);
		// No symbol: the anchor id identifies it; an end past the text is clamped.
		Assert.Equal(new CodeLensElement("Type", "", "a2", new OpenDevelop.Extensibility.Editor.TextRange(12, 8)), ExtensionCodeLensProvider.ToElement(context, anchors[1], 20));

		var items = adapter.ToItems(new[] {
			new CodeLensResult(1, 7, "plain", null, false),
			new CodeLensResult(0, 8, "click me", "tip", true, "Icons.16x16.Find"),
			new CodeLensResult(5, 9, "no anchor", null, false),
		}, anchors);
		Assert.Equal(new[] { ("a2", "plain", false), ("a1", "click me", true) }, items.Select(i => (i.AnchorId, i.Presentation.Title, i.Command != null)).ToArray());
		Assert.All(items, i => Assert.Equal(("extension:" + typeof(LengthCodeLensProvider).FullName, 1005, true), (i.ProviderId, i.Order, i.IsResolved)));
		Assert.Equal(("tip", "Icons.16x16.Find", (string?)null), (items[1].Presentation.Tooltip, items[1].Presentation.IconKey, items[0].Presentation.IconKey));
		Assert.IsType<Action>(items[1].Command!.Argument);
		Assert.NotEqual(items[0].LensId, items[1].LensId);

		// A lens with a menu opens it.
		var menu = Assert.Single(adapter.ToItems(new[] { new CodeLensResult(0, 9, "menu", null, false, null, new[] { new CodeLensMenuItem("Run", "Icons.16x16.Run") }) }, anchors));
		Assert.Equal("OpenLens.ShowMenu", menu.Command!.CommandId);
		var item = Assert.Single(Assert.IsType<ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensMenu>(menu.Command.Argument).Items);
		Assert.Equal(("Run", "Icons.16x16.Run"), (item.Title, item.IconKey));

		// Separators, the detail, the tooltip and the alternate reach the menu.
		var rich = Assert.Single(adapter.ToItems(new[] { new CodeLensResult(0, 10, "cases", null, false, null, new[] {
			new CodeLensMenuItem("(1, 2)", "UnitTesting.Status.Passed", "4 ms", "Passed (4ms)", false, "Debug This Case", "Icons.16x16.DebugSelection"),
			new CodeLensMenuItem(string.Empty, IsSeparator: true),
			new CodeLensMenuItem("Run All Cases"),
		}) }, anchors));
		var richItems = Assert.IsType<ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensMenu>(rich.Command!.Argument).Items;
		Assert.Equal(3, richItems.Count);
		Assert.Equal(("4 ms", "Passed (4ms)", false), (richItems[0].Detail, richItems[0].Tooltip, richItems[0].IsSeparator));
		Assert.Equal(("Debug This Case", "Icons.16x16.DebugSelection"), (richItems[0].Alternate!.Title, richItems[0].Alternate!.IconKey));
		Assert.True(richItems[1].IsSeparator);
		Assert.Null(richItems[2].Alternate);
	}

	[Fact]
	public async Task CodeLensAdapter_ShowsAPlaceholder_ForElementsThatAskForOne()
	{
		var adapter = new ExtensionCodeLensProvider(typeof(LengthCodeLensProvider), 5);
		var document = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId("/a/notes.txt", "net11.0");
		var context = new ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensDocumentContext(document, "/a/notes.txt", 0, p => 0);
		var span = new ICSharpCode.SharpDevelop.LanguageServices.TextSpan(new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(1, 1), new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(1, 1));
		var anchors = new[] {
			new ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchor("a1", document, new(span), ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchorKind.Method, "M", "C.M", 0, ShowPlaceholder: true),
			new ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchor("a2", document, new(span), ICSharpCode.SharpDevelop.LanguageServices.OpenLens.OpenLensAnchorKind.Type, null, null, 0),
		};
		var placeholder = Assert.Single(adapter.Placeholders(anchors));
		Assert.Equal(("a1", ExtensionCodeLensProvider.PlaceholderTitle, false), (placeholder.AnchorId, placeholder.Presentation.Title, placeholder.IsResolved));
		// A provider that creates its lenses when they are visible gets placeholders for every element.
		Assert.Equal(new[] { "a1", "a2" }, new ExtensionCodeLensProvider(typeof(LengthCodeLensProvider), 5, createWhenVisible: true).Placeholders(anchors).Select(i => i.AnchorId).ToArray());
		// Not attached to an editor: the placeholder resolves to no lens, in place.
		var resolved = await adapter.ResolveAsync(context, placeholder, CancellationToken.None);
		Assert.Equal((placeholder.LensId, true, ""), (resolved.LensId, resolved.IsResolved, resolved.Presentation.Title));

		// The flag crosses the process boundary and reaches the anchor.
		var tag = new OpenDevelop.Extensibility.Editor.TextMarkerTag(new OpenDevelop.Extensibility.Editor.TextRange(0, 2), new OpenDevelop.Extensibility.Editor.CodeLensTag(OpenDevelop.Extensibility.Editor.CodeElementKind.KnownValues.Method) { DisplayBeforeCreatingCodeLenses = true });
		var back = OpenDevelop.Extensibility.Remoting.RemoteTextMarkerTag.From(tag).ToTag();
		Assert.True(back.CodeLens!.Value.DisplayBeforeCreatingCodeLenses);
		var text = new ICSharpCode.AvalonEdit.Document.TextDocument("ab");
		Assert.True(Assert.Single(ExtensionTextViewTagger.ToAnchors("p", "/a/notes.txt", text, new[] { back })).ShowPlaceholder);
	}

	[Fact]
	public void ClassificationOpacities_CrossTheWire_AsAlpha()
	{
		var faded = OpenDevelop.Extensibility.Editor.ClassificationType.FromConfiguration(new OpenDevelop.Extensibility.Editor.ClassificationTypeConfiguration("faded") {
			Style = new OpenDevelop.Extensibility.Editor.ClassificationStyle("Faded") {
				ThemedColors = { [OpenDevelop.Extensibility.Editor.Theme.KnownValues.Light] = new(0x102030u, 0x405060u) },
				ForegroundOpacity = 0.5, BackgroundOpacity = 2,
			},
		});
		var back = RemoteTextMarkerTag.From(new OpenDevelop.Extensibility.Editor.ClassificationTag(new OpenDevelop.Extensibility.Editor.TextRange(0, 1), faded)).ToTag();
		Assert.Equal((0.5, 2.0), (back.ClassificationStyle!.ForegroundOpacity, back.ClassificationStyle.BackgroundOpacity));
		var look = ExtensionTextViewTagger.ClassificationLook(back, dark: false);
		Assert.Equal(System.Windows.Media.Color.FromArgb(128, 0x10, 0x20, 0x30), look.Foreground); // half
		Assert.Equal(System.Windows.Media.Color.FromArgb(255, 0x40, 0x50, 0x60), look.Background); // clamped to opaque
	}

	[Fact]
	public void ConfiguredClassificationTypes_CarryTheirStyle_AcrossTheWire_AndAreDrawnWithIt()
	{
		var range = new OpenDevelop.Extensibility.Editor.TextRange(1, 4);
		var todo = OpenDevelop.Extensibility.Editor.ClassificationType.FromConfiguration(new OpenDevelop.Extensibility.Editor.ClassificationTypeConfiguration("todo") {
			Style = new OpenDevelop.Extensibility.Editor.ClassificationStyle("To do") {
				ThemedColors = {
					[OpenDevelop.Extensibility.Editor.Theme.KnownValues.Light] = new(OpenDevelop.Extensibility.Editor.UIColor.Rgb(0x12, 0x34, 0x56), 0xFFEEDDu),
					[OpenDevelop.Extensibility.Editor.Theme.KnownValues.Dark] = new(OpenDevelop.Extensibility.Editor.UIColor.SysColors.COLOR_WINDOWTEXT, null),
				},
				TextStyle = OpenDevelop.Extensibility.Editor.TextStyle.Bold | OpenDevelop.Extensibility.Editor.TextStyle.Italic,
				FontFamily = "Consolas", FontSize = 9,
			},
			ParentClassifications = [OpenDevelop.Extensibility.Editor.ClassificationType.KnownValues.Comment],
		});
		OpenDevelop.Extensibility.Editor.TextMarkerTag tag = new OpenDevelop.Extensibility.Editor.ClassificationTag(range, todo);
		Assert.Equal(("todo", "comment", "To do"), (tag.Classification, tag.BaseClassification, tag.ClassificationStyle?.DisplayName));

		var back = RemoteTextMarkerTag.From(tag).ToTag();
		Assert.Equal(("todo", "comment"), (back.Classification, back.BaseClassification));
		var light = ExtensionTextViewTagger.ClassificationLook(back, dark: false);
		Assert.Equal(System.Windows.Media.Color.FromRgb(0x12, 0x34, 0x56), light.Foreground);
		Assert.Equal(System.Windows.Media.Color.FromRgb(0xFF, 0xEE, 0xDD), light.Background);
		Assert.Equal(System.Windows.FontWeights.Bold, light.Weight);
		Assert.Equal(System.Windows.FontStyles.Italic, light.Style);
		Assert.Equal(("Consolas", (double?)12), ExtensionTextViewTagger.ClassificationFont(back));
		// A system color is the platform's current one.
		var dark = ExtensionTextViewTagger.ClassificationLook(back, dark: true);
		Assert.Equal(System.Windows.SystemColors.WindowTextColor, dark.Foreground);
		Assert.Null(dark.Background);

		// A plain custom type stays uncolored and unstyled.
		var plain = ExtensionTextViewTagger.ClassificationLook(RemoteTextMarkerTag.From(new OpenDevelop.Extensibility.Editor.ClassificationTag(range, "mine")).ToTag(), dark: false);
		Assert.Equal(((System.Windows.Media.Color?)null, (System.Windows.Media.Color?)null), (plain.Foreground, plain.Background));
		Assert.Null(plain.Weight);
		Assert.Equal(((string?)null, (double?)null), ExtensionTextViewTagger.ClassificationFont(RemoteTextMarkerTag.From(new OpenDevelop.Extensibility.Editor.ClassificationTag(range, "mine")).ToTag()));
	}

	[Fact]
	public void MarkerStyles_CrossTheWire_AndDrawTheirBackgroundAndBorder()
	{
		var range = new OpenDevelop.Extensibility.Editor.TextRange(1, 4);
		var style = new OpenDevelop.Extensibility.Editor.TextMarkerStyleConfiguration("myMarker", "My marker") {
			ThemedColors = {
				[OpenDevelop.Extensibility.Editor.Theme.KnownValues.Light] = new(0xFFEEDDu, OpenDevelop.Extensibility.Editor.UIColor.Rgb(0x12, 0x34, 0x56)),
				[OpenDevelop.Extensibility.Editor.Theme.KnownValues.Dark] = new(OpenDevelop.Extensibility.Editor.UIColor.SysColors.COLOR_WINDOW, null),
			},
			BorderThickness = 1.5, BorderDashStyle = OpenDevelop.Extensibility.Editor.PenDashStyle.Dot, ZIndex = 3, IsUserVisible = false,
		};
		var tag = new OpenDevelop.Extensibility.Editor.TextMarkerTag(range, style, "tip");
		Assert.Equal((OpenDevelop.Extensibility.Editor.TextMarkerKind.Styled, (string?)null), (tag.Kind, tag.Classification));

		var back = RemoteTextMarkerTag.From(tag).ToTag();
		Assert.Equal((range, OpenDevelop.Extensibility.Editor.TextMarkerKind.Styled, "tip"), (back.Range, back.Kind, back.ToolTip));
		Assert.Equal(("myMarker", "My marker", (double?)1.5, "dot", 3, false), (back.MarkerStyle!.Name, back.MarkerStyle.DisplayName, back.MarkerStyle.BorderThickness, back.MarkerStyle.BorderDashStyle.Name, back.MarkerStyle.ZIndex, back.MarkerStyle.IsUserVisible));

		var light = ExtensionTextViewTagger.MarkerStyleLook(back, dark: false);
		Assert.Equal((System.Windows.Media.Color.FromRgb(0xFF, 0xEE, 0xDD), System.Windows.Media.Color.FromRgb(0x12, 0x34, 0x56)), (light.Background!.Value, light.Border!.Value));
		// A system color is the platform's current one, and the dark theme has no border.
		Assert.Equal(((System.Windows.Media.Color?)System.Windows.SystemColors.WindowColor, (System.Windows.Media.Color?)null), ExtensionTextViewTagger.MarkerStyleLook(back, dark: true));
		// Only light colors: a dark editor uses them; a zero thickness draws no border.
		var lightOnly = new OpenDevelop.Extensibility.Editor.TextMarkerTag(range, new OpenDevelop.Extensibility.Editor.TextMarkerStyleConfiguration("thin", "Thin") {
			ThemedColors = { [OpenDevelop.Extensibility.Editor.Theme.KnownValues.Light] = new(null, 0x000000u) }, BorderThickness = 0,
		});
		Assert.Equal(((System.Windows.Media.Color?)null, (System.Windows.Media.Color?)null), ExtensionTextViewTagger.MarkerStyleLook(RemoteTextMarkerTag.From(lightOnly).ToTag(), dark: true));

		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Editor.TextMarkerTag(range, OpenDevelop.Extensibility.Editor.TextMarkerKind.Styled));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Editor.TextMarkerStyleConfiguration(" ", "x"));
	}

	[Fact]
	public void MarkerBorders_MapVSDashStylesToDashPatterns()
	{
		Assert.Null(ExtensionTextViewTagger.Dashes(OpenDevelop.Extensibility.Editor.PenDashStyle.Solid));
		Assert.Equal(new double[] { 2, 2 }, ExtensionTextViewTagger.Dashes(OpenDevelop.Extensibility.Editor.PenDashStyle.Dash));
		Assert.Equal(new double[] { 0, 2 }, ExtensionTextViewTagger.Dashes(OpenDevelop.Extensibility.Editor.PenDashStyle.Dot));
		Assert.Equal(new double[] { 2, 2, 0, 2, 0, 2 }, ExtensionTextViewTagger.Dashes(OpenDevelop.Extensibility.Editor.PenDashStyle.DashDotDot));
	}

	[Fact]
	public void ClassificationTags_BecomeMarkerTags_RoundTripTheWire_AndColorKnownTypes()
	{
		var range = new OpenDevelop.Extensibility.Editor.TextRange(1, 4);
		OpenDevelop.Extensibility.Editor.TextMarkerTag tag = new OpenDevelop.Extensibility.Editor.ClassificationTag(range, OpenDevelop.Extensibility.Editor.ClassificationType.KnownValues.Keyword);
		Assert.Equal((range, OpenDevelop.Extensibility.Editor.TextMarkerKind.Classification, "keyword"), (tag.Range, tag.Kind, tag.Classification));
		var back = RemoteTextMarkerTag.From(tag).ToTag();
		Assert.Equal((tag.Range, tag.Kind, tag.Classification), (back.Range, back.Kind, back.Classification));
		Assert.Null(RemoteTextMarkerTag.From(new OpenDevelop.Extensibility.Editor.TextMarkerTag(range, OpenDevelop.Extensibility.Editor.TextMarkerKind.Error)).ToTag().Classification);
		// The Classification kind needs a type.
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Editor.TextMarkerTag(range, OpenDevelop.Extensibility.Editor.TextMarkerKind.Classification));
		Assert.Equal(OpenDevelop.Extensibility.Editor.ClassificationType.KnownValues.Comment, (OpenDevelop.Extensibility.Editor.ClassificationType)"Comment");

		// Known types take the Light+/Dark+ colors; an extension's own type keeps the text's color.
		Assert.Equal(System.Windows.Media.Color.FromRgb(0x00, 0x00, 0xFF), ExtensionTextViewTagger.ClassificationColor("keyword", dark: false));
		Assert.Equal(System.Windows.Media.Color.FromRgb(0x56, 0x9C, 0xD6), ExtensionTextViewTagger.ClassificationColor("Keyword", dark: true));
		Assert.Equal(System.Windows.Media.Color.FromRgb(0xA3, 0x15, 0x15), ExtensionTextViewTagger.ClassificationColor("string", dark: false));
		Assert.Null(ExtensionTextViewTagger.ClassificationColor("my type", dark: false));
	}

	static class ContributedClassifications
	{
		[OpenDevelop.Extensibility.Contribution]
		public static OpenDevelop.Extensibility.Editor.ClassificationTypeConfiguration Todo => new("od test todo") {
			Style = new OpenDevelop.Extensibility.Editor.ClassificationStyle("To do") {
				ThemedColors = { [OpenDevelop.Extensibility.Editor.Theme.KnownValues.Light] = new(OpenDevelop.Extensibility.Editor.UIColor.Rgb(0xAA, 0x00, 0xAA), null) },
			},
			ParentClassifications = new[] { OpenDevelop.Extensibility.Editor.ClassificationType.KnownValues.Comment },
		};

		// Not a contribution: never registered.
		public static OpenDevelop.Extensibility.Editor.ClassificationTypeConfiguration Hidden => new("od test hidden");
	}

	[Fact]
	public void ContributedClassificationTypes_ColorTagsThatNameThem()
	{
		var range = new OpenDevelop.Extensibility.Editor.TextRange(0, 3);
		OpenDevelop.Extensibility.Editor.ClassificationTypeConfiguration.RegisterContributions(typeof(ExtensionToolWindowTests).Assembly);
		Assert.Null(OpenDevelop.Extensibility.Editor.ClassificationTypeConfiguration.Find("od test hidden"));

		// A tag naming the type (any case) takes its contributed style and parent, across the wire too.
		OpenDevelop.Extensibility.Editor.TextMarkerTag tag = new OpenDevelop.Extensibility.Editor.ClassificationTag(range, OpenDevelop.Extensibility.Editor.ClassificationType.Custom("OD Test Todo"));
		Assert.Equal(("To do", "comment"), (tag.ClassificationStyle?.DisplayName, tag.BaseClassification));
		var back = RemoteTextMarkerTag.From(tag).ToTag();
		Assert.Equal(System.Windows.Media.Color.FromRgb(0xAA, 0x00, 0xAA), ExtensionTextViewTagger.ClassificationLook(back, dark: false).Foreground);
		// An unknown name stays uncolored.
		OpenDevelop.Extensibility.Editor.TextMarkerTag other = new OpenDevelop.Extensibility.Editor.ClassificationTag(range, OpenDevelop.Extensibility.Editor.ClassificationType.Custom("od test other"));
		Assert.Null(other.ClassificationStyle);
	}

	[Fact]
	public void MarkerTags_RoundTripTheWire_AndRejectNegativeRanges()
	{
		var tag = new OpenDevelop.Extensibility.Editor.TextMarkerTag(new OpenDevelop.Extensibility.Editor.TextRange(2, 3), OpenDevelop.Extensibility.Editor.TextMarkerKind.Highlight, "tip");
		var back = RemoteTextMarkerTag.From(tag).ToTag();
		Assert.Equal((tag.Range, tag.Kind, tag.ToolTip), (back.Range, back.Kind, back.ToolTip));
		Assert.Throws<ArgumentOutOfRangeException>(() => new OpenDevelop.Extensibility.Editor.TextMarkerTag(new OpenDevelop.Extensibility.Editor.TextRange(-1, 1), OpenDevelop.Extensibility.Editor.TextMarkerKind.Error));
	}

	internal sealed class NullHost : OpenDevelop.Extensibility.Hosting.IExtensibilityHost
	{
		public Task<int> ShowPromptAsync(OpenDevelop.Extensibility.Hosting.PromptRequest request, CancellationToken cancellationToken) => Task.FromResult(0);
		// As SDExtensibilityHost: the channels of the open visualizers.
		public Task<byte[]> RequestVisualizerDataAsync(int objectSourceId, byte[]? message, CancellationToken cancellationToken)
			=> VisualizerObjectSources.Get(objectSourceId).TransferAsync(message!, cancellationToken);
		public Task ReplaceVisualizerTargetAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken)
			=> VisualizerObjectSources.Get(objectSourceId).ReplaceAsync(message, cancellationToken);
		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult("");
		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		public Task<OpenDevelop.Extensibility.Hosting.IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken) => throw new NotSupportedException();
		/// <summary>Paths open in a text editor (empty text).</summary>
		public readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> TextViews = new();
		public Task<OpenDevelop.Extensibility.Editor.TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken)
			=> Task.FromResult(TextViews.ContainsKey(path)
				? new OpenDevelop.Extensibility.Editor.TextViewSnapshot(new OpenDevelop.Extensibility.Editor.TextDocumentSnapshot(path, ""), new OpenDevelop.Extensibility.Editor.TextRange(0, 0), 0)
				: null);
		public Task ApplyEditsAsync(IReadOnlyList<OpenDevelop.Extensibility.Hosting.DocumentEdit> edits, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken) => Task.FromResult<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?>(null);
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new Nothing());
		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Action<string>? TextSink;
		public Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			TextSink = sink;
			return Task.FromResult<IDisposable>(new Nothing());
		}

		sealed class Nothing : IDisposable
		{
			public void Dispose() { }
		}
		public Task<IDisposable> SubscribeSolutionEventsAsync(Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?> sink, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task UpdateWorkspaceAsync(IReadOnlyList<OpenDevelop.Extensibility.Workspaces.ProjectChange> changes, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task ExecuteIdeCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task OpenTerminalAsync(OpenDevelop.Extensibility.Shell.TerminalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken) => Task.CompletedTask;
		public readonly System.Collections.Concurrent.ConcurrentQueue<Exception> Errors = new();
		public void ReportError(Exception exception) => Errors.Enqueue(exception);
	}
}
