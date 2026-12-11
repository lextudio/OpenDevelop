using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// A WPF control of an in-process extension as the content of its tool window, document editor, dialog or options page
	/// (VisualStudio.Extensibility's class of the same name): for content that remote XAML cannot express, such as a text
	/// editor or a tree with its own drag and drop. The control must be created on the UI thread;
	/// <see cref="CreateAsync"/> switches to it. An <see cref="IDisposable"/> control is disposed with the content.
	/// </summary>
	public sealed class WpfControlWrapper : RemoteUserControl
	{
		const string ControlXaml = "<ContentControl Focusable=\"False\" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Content=\"{Binding Control}\" />";

		readonly FrameworkElement control;

		public WpfControlWrapper(FrameworkElement control) : this(control, new ControlModel(control))
		{
		}

		WpfControlWrapper(FrameworkElement control, object dataContext) : base(dataContext, ControlXaml)
		{
			this.control = control;
		}

		/// <summary>The wrapped control.</summary>
		public FrameworkElement Control => control;

		/// <summary>
		/// The element that gets the keyboard focus when the user activates the tool window; null leaves the focus alone.
		/// </summary>
		public IInputElement InitiallyFocusedControl {
			get => (DataContext as ControlModel)?.InitiallyFocusedControl;
			init => ((ControlModel)DataContext).InitiallyFocusedControl = value;
		}

		/// <summary>Creates the control on the UI thread and wraps it.</summary>
		public static async Task<RemoteUserControl> CreateAsync(Func<FrameworkElement> create, CancellationToken cancellationToken)
		{
			if (create == null)
				throw new ArgumentNullException(nameof(create));
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			return create() is { } control ? new WpfControlWrapper(control) : throw new InvalidOperationException("No control was created.");
		}

		/// <summary>
		/// The content of an <see cref="OptionsPage"/>: creates the control on the UI thread, with its options loaded, and
		/// calls <paramref name="save"/> there when the user accepts the Options dialog.
		/// </summary>
		public static async Task<RemoteUserControl> CreateOptionsPageAsync<T>(Func<T> create, Action<T> save, CancellationToken cancellationToken)
			where T : FrameworkElement
		{
			if (create == null)
				throw new ArgumentNullException(nameof(create));
			if (save == null)
				throw new ArgumentNullException(nameof(save));
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			T control = create();
			return new WpfControlWrapper(control, new OptionsControlModel(control, () => save(control)));
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && control is IDisposable disposable)
				SD.MainThread.InvokeIfRequired(disposable.Dispose);
			base.Dispose(disposing);
		}

		/// <summary>The data context the wrapping XAML binds to.</summary>
		public sealed class ControlModel : INotifyPropertyChanged
		{
			internal ControlModel(FrameworkElement control)
			{
				Control = control ?? throw new ArgumentNullException(nameof(control));
			}

			public FrameworkElement Control { get; }

			internal IInputElement InitiallyFocusedControl { get; set; }

			// The control never changes; a binding to a class without the interface would keep the model alive.
			public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
		}

		/// <summary>The data context of an options page's control: it is told when the dialog is accepted.</summary>
		public sealed class OptionsControlModel : OptionsPageModel
		{
			internal OptionsControlModel(FrameworkElement control, Action save)
			{
				Control = control ?? throw new ArgumentNullException(nameof(control));
				Saved += delegate { save(); };
			}

			public FrameworkElement Control { get; }
		}
	}
}
