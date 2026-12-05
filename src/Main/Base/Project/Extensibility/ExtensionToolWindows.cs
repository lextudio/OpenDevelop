using System;
using System.Collections.Generic;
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
		int disposed;

		public ToolWindowSession(string xaml, object dataContext, Action dispose)
		{
			Xaml = xaml ?? throw new ArgumentNullException(nameof(xaml));
			DataContext = dataContext ?? throw new ArgumentNullException(nameof(dataContext));
			this.dispose = dispose ?? throw new ArgumentNullException(nameof(dispose));
		}

		public string Xaml { get; }

		/// <summary>The extension's own data context in process; a <see cref="RemoteDataContext"/>'s object out of process.</summary>
		public object DataContext { get; }

		public void Dispose()
		{
			if (Interlocked.Exchange(ref disposed, 1) == 0)
				dispose();
		}
	}

	/// <summary>
	/// The IDE's copy of an out-of-process data context, as a <see cref="RemoteObject"/> the XAML binds to: value
	/// properties hold the extension's values and are written back when a binding changes them; commands are
	/// <see cref="RemoteCommand"/>s that run the extension's command. The extension's changes arrive through
	/// <c>postToMainThread</c>, so bindings only ever see the main thread.
	/// </summary>
	public sealed class RemoteDataContext : IDisposable
	{
		readonly ExtensionProcessHost process;
		readonly int id;
		readonly RemoteObject remote = new RemoteObject();
		readonly HashSet<string> valueNames;
		readonly Action<Action> postToMainThread;
		readonly Action<Exception> reportError;
		string applying;

		public RemoteDataContext(ExtensionProcessHost process, RemoteToolWindowContent content, Action<Action> postToMainThread, Action<Exception> reportError)
		{
			this.process = process ?? throw new ArgumentNullException(nameof(process));
			if (content == null)
				throw new ArgumentNullException(nameof(content));
			this.postToMainThread = postToMainThread ?? throw new ArgumentNullException(nameof(postToMainThread));
			this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
			id = content.Id;
			valueNames = new HashSet<string>(content.Properties.Keys, StringComparer.Ordinal);
			foreach (var pair in content.Properties)
				remote.Define(pair.Key, pair.Value, writable: true);
			foreach (string command in content.Commands)
				remote.Define(command, new RemoteCommand(this, command), writable: false);
			remote.PropertyChanged += OnLocalChange;
			process.DataContextChanged += OnRemoteChange;
		}

		/// <summary>The object the XAML binds to.</summary>
		public object Object => remote;

		void OnRemoteChange(int changedId, string name, object value)
		{
			if (changedId != id || !valueNames.Contains(name))
				return;
			postToMainThread(() => {
				applying = name;
				try {
					remote.Set(name, value);
				} finally {
					applying = null;
				}
			});
		}

		void OnLocalChange(object sender, PropertyChangedEventArgs e)
		{
			string name = e.PropertyName;
			if (name == null || name == applying || !valueNames.Contains(name))
				return;
			Report(process.SetDataContextValueAsync(id, name, remote.Get(name), CancellationToken.None));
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
			readonly List<PropertyDescriptor> descriptors = new List<PropertyDescriptor>();

			public event PropertyChangedEventHandler PropertyChanged;

			internal void Define(string name, object value, bool writable)
			{
				values[name] = value;
				descriptors.Add(new ValueDescriptor(name, writable));
			}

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

				public ValueDescriptor(string name, bool writable) : base(name, null)
				{
					this.writable = writable;
				}

				public override Type ComponentType => typeof(RemoteObject);
				public override bool IsReadOnly => !writable;
				public override Type PropertyType => typeof(object);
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
			readonly string name;
			int running;

			internal RemoteCommand(RemoteDataContext owner, string name)
			{
				this.owner = owner;
				this.name = name;
			}

			public event EventHandler CanExecuteChanged;

			public bool CanExecute(object parameter) => Volatile.Read(ref running) == 0;

			public void Execute(object parameter) => _ = ExecuteAsync(parameter);

			/// <summary>Runs the extension's command; exceptions are reported, not thrown.</summary>
			public async Task ExecuteAsync(object parameter)
			{
				if (Interlocked.Exchange(ref running, 1) != 0)
					return;
				CanExecuteChanged?.Invoke(this, EventArgs.Empty);
				try {
					// Only simple parameters cross the wire; a binding's element or object parameter is dropped.
					object wireParameter = parameter is string or bool or int or long or double ? parameter : null;
					await owner.process.InvokeDataContextCommandAsync(owner.id, name, wireParameter, CancellationToken.None).ConfigureAwait(false);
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
