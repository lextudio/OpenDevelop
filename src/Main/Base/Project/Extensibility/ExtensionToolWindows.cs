using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Dynamic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Remoting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The content of an extension tool window as the IDE renders it: the XAML, the object to bind it to, and what to
	/// dispose when the pad closes.
	/// </summary>
	public sealed class ToolWindowSession : IDisposable
	{
		readonly Action dispose;
		readonly Action<bool> visibilityChanged;
		int disposed;
		string title;

		/// <param name="visibilityChanged">Told (on the main thread) when the content becomes visible or not; null when the part does not care.</param>
		public ToolWindowSession(string xaml, object dataContext, Action dispose, Task ended = null, Action<bool> visibilityChanged = null)
		{
			Xaml = xaml ?? throw new ArgumentNullException(nameof(xaml));
			DataContext = dataContext ?? throw new ArgumentNullException(nameof(dataContext));
			this.dispose = dispose ?? throw new ArgumentNullException(nameof(dispose));
			Ended = ended ?? new TaskCompletionSource<bool>().Task;
			this.visibilityChanged = visibilityChanged;
		}

		/// <summary>Called by the renderer when the content becomes visible or not; ignored after <see cref="Dispose"/>.</summary>
		public void SetVisible(bool visible)
		{
			if (Volatile.Read(ref disposed) != 0)
				return;
			if (visible && Interlocked.Exchange(ref shown, 1) == 0)
				ControlLoaded?.Invoke();
			visibilityChanged?.Invoke(visible);
		}

		int shown;

		/// <summary>Called (on the main thread) the first time the content becomes visible; null when nobody cares.</summary>
		public Action ControlLoaded { get; set; }

		/// <summary>The title the extension set, or null while it keeps the configured one.</summary>
		public string Title => Volatile.Read(ref title);

		/// <summary>Raised, on any thread, when the extension sets another title.</summary>
		public event EventHandler TitleChanged;

		/// <summary>Records a title the extension set.</summary>
		public void SetTitle(string value)
		{
			if (value == null || Volatile.Read(ref disposed) != 0)
				return;
			Volatile.Write(ref title, value);
			TitleChanged?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// Completes when the content stops working on its own: the extension's add-in host process exited or crashed.
		/// Never completes in process.
		/// </summary>
		public Task Ended { get; }

		public string Xaml { get; }

		/// <summary>The extension's own data context in process; a <see cref="RemoteDataContext"/>'s object out of process.</summary>
		public object DataContext { get; }

		/// <summary>
		/// Tells a debugger visualizer's target its value changed state (it raises StateChanged); null for other content.
		/// Ignored after <see cref="Dispose"/>.
		/// </summary>
		public Action<OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetStateNotification> NotifyTargetState { get; set; }

		/// <summary>Calls <see cref="NotifyTargetState"/> unless the session ended.</summary>
		public void NotifyTarget(OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetStateNotification state)
		{
			if (Volatile.Read(ref disposed) == 0)
				NotifyTargetState?.Invoke(state);
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref disposed, 1) == 0)
				dispose();
		}
	}

	/// <summary>
	/// The IDE's copy of an out-of-process data context: each remote object is a <see cref="RemoteObject"/> the XAML binds
	/// to, each remote collection an <see cref="ObservableCollection{T}"/>. Plain value properties are written back when
	/// a binding changes them; commands are <see cref="RemoteCommand"/>s that run the extension's command. The
	/// extension's changes arrive through <c>postToMainThread</c>, so bindings only ever see the main thread.
	/// </summary>
	public sealed class RemoteDataContext : IDisposable
	{
		readonly ExtensionProcessHost process;
		readonly int id;
		readonly Dictionary<int, RemoteObject> objects = new Dictionary<int, RemoteObject>();
		readonly Dictionary<int, ObservableCollection<object>> collections = new Dictionary<int, ObservableCollection<object>>();
		readonly Action<Action> postToMainThread;
		readonly Action<Exception> reportError;
		readonly RemoteObject root;
		(int, string)? applying;

		public RemoteDataContext(ExtensionProcessHost process, RemoteToolWindowContent content, Action<Action> postToMainThread, Action<Exception> reportError)
		{
			this.process = process ?? throw new ArgumentNullException(nameof(process));
			if (content == null)
				throw new ArgumentNullException(nameof(content));
			this.postToMainThread = postToMainThread ?? throw new ArgumentNullException(nameof(postToMainThread));
			this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
			id = content.Id;
			root = MaterializeObject(content.Root);
			process.DataContextChanged += OnRemoteChange;
			process.DataContextCollectionChanged += OnRemoteCollectionChange;
			process.DataContextCommandChanged += OnRemoteCommandChange;
		}

		/// <summary>The object the XAML binds to.</summary>
		public object Object => root;

		object Materialize(RemoteValue value)
		{
			switch (value?.Kind) {
				case RemoteValue.ObjectKind when value.Object != null:
					return MaterializeObject(value.Object);
				case RemoteValue.XamlKind when value.Value != null:
					return new OpenDevelop.Extensibility.ToolWindows.XamlFragment(Convert.ToString(value.Value, System.Globalization.CultureInfo.InvariantCulture));
				case RemoteValue.CollectionKind when value.Collection != null:
					if (collections.TryGetValue(value.Collection.Id, out var known))
						return known;
					var collection = new ObservableCollection<object>();
					collections[value.Collection.Id] = collection;
					foreach (RemoteValue item in value.Collection.Items)
						collection.Add(Materialize(item));
					return collection;
				default:
					return Plain(value?.Value);
			}
		}

		/// <summary>
		/// JSON reads every integer as Int64, and a binding does not set that on the Int32 most properties take
		/// (SelectedIndex, Grid.Row): it leaves the property alone without a word.
		/// </summary>
		internal static object Plain(object value) => value is long number and >= int.MinValue and <= int.MaxValue ? (int)number : value;

		RemoteObject MaterializeObject(RemoteObjectDescription description)
		{
			if (objects.TryGetValue(description.Id, out RemoteObject known))
				return known;
			var remote = new RemoteObject(description.Id);
			objects[description.Id] = remote;
			foreach (var pair in description.Properties) {
				if (description.References.Contains(pair.Key))
					remote.DefineReference(pair.Key, Materialize(pair.Value));
				else
					remote.Define(pair.Key, Materialize(pair.Value), writable: pair.Value.Kind == RemoteValue.ValueKind);
			}
			foreach (string command in description.Commands)
				remote.Define(command, new RemoteCommand(this, description.Id, command, !description.DisabledCommands.Contains(command)), writable: false);
			remote.PropertyChanged += OnLocalChange;
			return remote;
		}

		void OnRemoteChange(int changedId, int objectId, string name, RemoteValue value)
		{
			if (changedId != id)
				return;
			postToMainThread(() => {
				if (!objects.TryGetValue(objectId, out RemoteObject target) || !target.Has(name))
					return;
				applying = (objectId, name);
				try {
					target.Set(name, Materialize(value));
				} finally {
					applying = null;
				}
			});
		}

		// A command parameter: a plain value, or an object or collection of this data context by id (the extension gets
		// its own instance). Anything else, such as a UI element, cannot cross and is sent as null.
		internal RemoteValue ToWire(object parameter)
		{
			switch (parameter) {
				case null:
					return null;
				case string or bool or int or long or double or float or decimal:
					return new RemoteValue { Value = parameter };
				case RemoteObject remote when objects.TryGetValue(remote.Id, out RemoteObject known) && known == remote:
					return new RemoteValue { Kind = RemoteValue.ObjectKind, Object = new RemoteObjectDescription { Id = remote.Id } };
			}
			foreach (var pair in collections) {
				if (ReferenceEquals(pair.Value, parameter))
					return new RemoteValue { Kind = RemoteValue.CollectionKind, Collection = new RemoteCollectionDescription { Id = pair.Key } };
			}
			return null;
		}

		void OnRemoteCommandChange(int changedId, int objectId, string name, bool canExecute)
		{
			if (changedId != id)
				return;
			postToMainThread(() => {
				if (objects.TryGetValue(objectId, out RemoteObject target) && target.Has(name) && target.Get(name) is RemoteCommand command)
					command.SetCanExecute(canExecute);
			});
		}

		void OnRemoteCollectionChange(int changedId, int collectionId, RemoteCollectionChange change)
		{
			if (changedId != id)
				return;
			postToMainThread(() => {
				if (!collections.TryGetValue(collectionId, out var collection))
					return;
				try {
					Apply(collection, change);
				} catch (ArgumentOutOfRangeException ex) {
					reportError(new InvalidOperationException("A remote collection change did not fit the IDE's copy.", ex));
				}
			});
		}

		void Apply(ObservableCollection<object> collection, RemoteCollectionChange change)
		{
			switch (change.Action) {
				case RemoteCollectionChange.Add:
					for (int i = 0; i < change.Items.Count; i++)
						collection.Insert(change.Index + i, Materialize(change.Items[i]));
					break;
				case RemoteCollectionChange.Remove:
					for (int i = 0; i < change.Count; i++)
						collection.RemoveAt(change.Index);
					break;
				case RemoteCollectionChange.Replace:
					for (int i = 0; i < change.Items.Count; i++)
						collection[change.Index + i] = Materialize(change.Items[i]);
					break;
				case RemoteCollectionChange.Move:
					for (int i = 0; i < Math.Max(1, change.Count); i++)
						collection.Move(change.OldIndex + i, change.Index + i);
					break;
				default:
					collection.Clear();
					foreach (RemoteValue item in change.Items)
						collection.Add(Materialize(item));
					break;
			}
		}

		void OnLocalChange(object sender, PropertyChangedEventArgs e)
		{
			var target = (RemoteObject)sender;
			string name = e.PropertyName;
			if (name == null || applying == (target.Id, name) || !target.IsWritable(name))
				return;
			if (target.IsReference(name)) {
				// An object of this data context (by id) or null; anything else (a UI element, say) cannot cross.
				object value = target.Get(name);
				if (value is RemoteObject referenced && objects.TryGetValue(referenced.Id, out RemoteObject known) && known == referenced)
					Report(process.SetDataContextReferenceAsync(id, target.Id, name, referenced.Id, CancellationToken.None));
				else if (value == null)
					Report(process.SetDataContextReferenceAsync(id, target.Id, name, null, CancellationToken.None));
				else
					reportError(new InvalidOperationException($"{name} can only be set to an object of the extension's data context."));
				return;
			}
			Report(process.SetDataContextValueAsync(id, target.Id, name, target.Get(name), CancellationToken.None));
		}

		async void Report(Task task)
		{
			try {
				await task.ConfigureAwait(false);
			} catch (Exception ex) {
				reportError(ex);
			}
		}

		public void Dispose()
		{
			process.DataContextChanged -= OnRemoteChange;
			process.DataContextCollectionChanged -= OnRemoteCollectionChange;
			process.DataContextCommandChanged -= OnRemoteCommandChange;
			foreach (RemoteObject remote in objects.Values)
				remote.PropertyChanged -= OnLocalChange;
			process.CloseToolWindow(id);
		}

		/// <summary>
		/// A bag of named values that WPF binds to through <see cref="ICustomTypeDescriptor"/>. Not an ExpandoObject:
		/// WPF binds to dynamic objects only through its optional PresentationFramework-SystemCore assembly, which the
		/// LibreWPF payload does not ship, and such bindings then fail silently.
		/// </summary>
		public sealed class RemoteObject : CustomTypeDescriptor, INotifyPropertyChanged
		{
			readonly Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);
			readonly HashSet<string> writable = new HashSet<string>(StringComparer.Ordinal);
			readonly List<PropertyDescriptor> descriptors = new List<PropertyDescriptor>();

			internal RemoteObject(int id)
			{
				Id = id;
			}

			/// <summary>The extension's id of the object this copies.</summary>
			public int Id { get; }

			public event PropertyChangedEventHandler PropertyChanged;

			internal void Define(string name, object value, bool writable)
			{
				values[name] = value;
				if (writable)
					this.writable.Add(name);
				descriptors.Add(new ValueDescriptor(name, writable, value is int ? typeof(int) : typeof(object)));
			}

			readonly HashSet<string> references = new HashSet<string>(StringComparer.Ordinal);

			/// <summary>An object property a binding may set to another object of the data context, or null.</summary>
			internal void DefineReference(string name, object value)
			{
				Define(name, value, writable: true);
				references.Add(name);
			}

			public bool IsReference(string name) => references.Contains(name);

			public bool Has(string name) => values.ContainsKey(name);

			/// <summary>Whether a binding may write the property: a plain value or a reference, not a collection or command.</summary>
			public bool IsWritable(string name) => writable.Contains(name);

			public object Get(string name) => values.TryGetValue(name, out object value) ? value : null;

			public void Set(string name, object value)
			{
				if (!values.ContainsKey(name))
					throw new ArgumentException("No property " + name);
				if (Equals(values[name], value))
					return;
				values[name] = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
			}

			public override PropertyDescriptorCollection GetProperties() => new PropertyDescriptorCollection(descriptors.ToArray(), true);
			public override PropertyDescriptorCollection GetProperties(Attribute[] attributes) => GetProperties();
			public override object GetPropertyOwner(PropertyDescriptor pd) => this;

			sealed class ValueDescriptor : PropertyDescriptor
			{
				readonly bool writable;

				public ValueDescriptor(string name, bool writable, Type type) : base(name, null)
				{
					this.writable = writable;
					PropertyType = type;
				}

				public override Type ComponentType => typeof(RemoteObject);
				public override bool IsReadOnly => !writable;
				/// <summary>Int32 for an integer: a binding converts that to the number its target takes, but not a number in an object.</summary>
				public override Type PropertyType { get; }
				public override bool CanResetValue(object component) => false;
				public override void ResetValue(object component) { }
				public override bool ShouldSerializeValue(object component) => false;
				public override object GetValue(object component) => ((RemoteObject)component).Get(Name);
				public override void SetValue(object component, object value) => ((RemoteObject)component).Set(Name, value);
			}
		}

		/// <summary>Runs a data context command in the extension, one execution at a time.</summary>
		public sealed class RemoteCommand : System.Windows.Input.ICommand
		{
			readonly RemoteDataContext owner;
			readonly int objectId;
			readonly string name;
			int running;
			bool enabled;

			internal RemoteCommand(RemoteDataContext owner, int objectId, string name, bool canExecute)
			{
				this.owner = owner;
				this.objectId = objectId;
				this.name = name;
				enabled = canExecute;
			}

			public event EventHandler CanExecuteChanged;

			/// <summary>False while the extension's command is disabled or an execution of it runs.</summary>
			public bool CanExecute(object parameter) => Volatile.Read(ref enabled) && Volatile.Read(ref running) == 0;

			// On the main thread.
			internal void SetCanExecute(bool canExecute)
			{
				if (Volatile.Read(ref enabled) == canExecute)
					return;
				Volatile.Write(ref enabled, canExecute);
				CanExecuteChanged?.Invoke(this, EventArgs.Empty);
			}

			public void Execute(object parameter) => _ = ExecuteAsync(parameter);

			/// <summary>Runs the extension's command; exceptions are reported, not thrown.</summary>
			public async Task ExecuteAsync(object parameter)
			{
				if (Interlocked.Exchange(ref running, 1) != 0)
					return;
				CanExecuteChanged?.Invoke(this, EventArgs.Empty);
				try {
					RemoteValue wireParameter = owner.ToWire(parameter);
					await owner.process.InvokeDataContextCommandAsync(owner.id, objectId, name, wireParameter, CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					owner.reportError(ex);
				} finally {
					Volatile.Write(ref running, 0);
					owner.postToMainThread(() => CanExecuteChanged?.Invoke(this, EventArgs.Empty));
				}
			}
		}
	}
}
