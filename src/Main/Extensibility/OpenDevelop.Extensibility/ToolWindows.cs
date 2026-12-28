using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace OpenDevelop.Extensibility.ToolWindows
{
	/// <summary>Where a tool window first docks.</summary>
	public readonly struct ToolWindowPlacement : IEquatable<ToolWindowPlacement>
	{
		// 0 is Left, so a default value docks on the left as the enum this replaces did.
		readonly int kind;
		readonly Guid dockedTo;

		ToolWindowPlacement(int kind, Guid dockedTo = default)
		{
			this.kind = kind;
			this.dockedTo = dockedTo;
		}

		public static ToolWindowPlacement Left => new(0);

		public static ToolWindowPlacement Right => new(1);

		public static ToolWindowPlacement Bottom => new(2);

		/// <summary>In its own floating window; docking it again puts it on the right.</summary>
		public static ToolWindowPlacement Floating => new(3);

		/// <summary>In the document area, as a tab beside the open files (a start page, a report).</summary>
		public static ToolWindowPlacement DocumentWell => new(4);

		/// <summary>
		/// As a tab beside another tool window, as VisualStudio.Extensibility's <c>DockedTo</c>: VS's well-known tool window
		/// GUIDs (Solution Explorer, Error List, Output, Properties, Toolbox, Task List, Class View, Document Outline, Find
		/// Results, Bookmarks, Code Definition) name the IDE's matching pads, and an extension tool window class's own
		/// <see cref="Type.GUID"/> names that tool window. When the other window is not shown, the tool window docks on the
		/// configuration's <see cref="ToolWindowConfiguration.DockDirection"/> side, or on the right.
		/// </summary>
		public static ToolWindowPlacement DockedTo(Guid toolWindowGuid)
			=> toolWindowGuid == Guid.Empty ? throw new ArgumentException("A tool window GUID is required.", nameof(toolWindowGuid)) : new(5, toolWindowGuid);

		public static implicit operator ToolWindowPlacement(Guid toolWindowGuid) => DockedTo(toolWindowGuid);

		/// <summary>The tool window a <see cref="DockedTo"/> placement docks beside; null for the other placements.</summary>
		public Guid? DockedToWindow => kind == 5 ? dockedTo : null;

		public bool Equals(ToolWindowPlacement other) => other.kind == kind && other.dockedTo == dockedTo;

		public override bool Equals(object? obj) => obj is ToolWindowPlacement other && Equals(other);

		public override int GetHashCode() => HashCode.Combine(kind, dockedTo);

		public static bool operator ==(ToolWindowPlacement left, ToolWindowPlacement right) => left.Equals(right);

		public static bool operator !=(ToolWindowPlacement left, ToolWindowPlacement right) => !left.Equals(right);

		/// <summary>The placement's name, as the add-in manifest's dock position uses it.</summary>
		public override string ToString() => kind switch {
			1 => "Right",
			2 => "Bottom",
			3 => "Floating",
			4 => "Document",
			5 => "DockedTo:" + dockedTo.ToString("D"),
			_ => "Left",
		};
	}

	/// <summary>Describes a <see cref="ToolWindow"/>; read at build time from an uninitialized instance.</summary>
	public sealed class ToolWindowConfiguration
	{
		/// <summary>A configuration whose <see cref="Title"/> is set as a property, as in VisualStudio.Extensibility.</summary>
		public ToolWindowConfiguration()
		{
		}

		public ToolWindowConfiguration(string title)
		{
			Title = title ?? throw new ArgumentNullException(nameof(title));
		}

		/// <summary>The tool window's caption; required. May be a <c>${res:...}</c> resource reference.</summary>
		public string Title { get; init; } = null!;

		public ToolWindowPlacement Placement { get; init; } = ToolWindowPlacement.Right;

		/// <summary>
		/// The side the tool window docks to; when set it overrides the side <see cref="Placement"/> names (a
		/// <see cref="ToolWindowPlacement.Floating"/> window returns to it when docked again). Ignored for
		/// <see cref="ToolWindowPlacement.DocumentWell"/>.
		/// </summary>
		public ToolWindowDockDirection? DockDirection { get; init; }

		/// <summary>
		/// False keeps the tool window closed until something shows it (a command, the View menu); true, the default,
		/// lets the IDE open it in the default layout.
		/// </summary>
		public bool AllowAutoCreation { get; init; } = true;

		/// <summary>
		/// When set, the tool window is shown only while the constraint holds: the IDE re-evaluates it when the active
		/// document, project or solution changes, hides the window when it stops holding and brings back a window it hid.
		/// Ignored for <see cref="ToolWindowPlacement.DocumentWell"/>.
		/// </summary>
		public ActivationConstraint? VisibleWhen { get; init; }

		/// <summary>The icon the View menu shows beside the tool window's name. OpenDevelop's addition.</summary>
		public ImageMoniker? Icon { get; init; }

		/// <summary>
		/// Which menu lists the tool window: <c>Main</c> (the default) the View menu, <c>Tools</c> its Tools submenu,
		/// <c>Debugger</c> the Debug menu's list of windows. A name no menu lists leaves showing it to the extension's own
		/// commands. OpenDevelop's addition.
		/// </summary>
		public string Category { get; init; } = "Main";

		/// <summary>
		/// A toolbar shown above the tool window's content, as in VisualStudio.Extensibility. Its commands run with the tool
		/// window as their caller and keep their <c>EnabledWhen</c>/<c>VisibleWhen</c>.
		/// </summary>
		public ToolWindowToolbar? Toolbar { get; init; }
	}

	/// <summary>The toolbar of a tool window (<see cref="ToolWindowConfiguration.Toolbar"/>).</summary>
	public sealed class ToolWindowToolbar
	{
		/// <param name="toolbar">
		/// What the toolbar holds; usually a [Contribution] static property, which then is not also a main-window toolbar.
		/// </param>
		public ToolWindowToolbar(Commands.ToolbarConfiguration toolbar)
		{
			Toolbar = toolbar ?? throw new ArgumentNullException(nameof(toolbar));
		}

		public Commands.ToolbarConfiguration Toolbar { get; }

		/// <summary>The edge of the tool window the toolbar sits on; <see cref="ToolbarPlacement.Top"/> unless set.</summary>
		public ToolbarPlacement Placement { get; init; } = ToolbarPlacement.Top;
	}

	/// <summary>The edge of a tool window its toolbar sits on (<see cref="ToolWindowToolbar.Placement"/>).</summary>
	public enum ToolbarPlacement
	{
		Top,
		/// <summary>A vertical toolbar along the left edge.</summary>
		Left,
		/// <summary>A vertical toolbar along the right edge.</summary>
		Right,
		Bottom,
	}

	/// <summary>The side of the main window a tool window docks to.</summary>
	public enum ToolWindowDockDirection
	{
		Left,
		Right,
		Top,
		Bottom,
	}

	/// <summary>
	/// A tool window an extension contributes ([Contribution]): the IDE creates it the first time it is shown and
	/// renders the <see cref="RemoteUserControl"/> it returns. Mirrors VisualStudio.Extensibility's ToolWindow.
	/// </summary>
	public abstract class ToolWindow : ExtensionPart, IDisposable, INotifyPropertyChanged
	{
		readonly object visibilityGate = new();
		Task lastVisibility = Task.CompletedTask;
		bool? lastVisible;
		string? title;

		public abstract ToolWindowConfiguration ToolWindowConfiguration { get; }

		public event PropertyChangedEventHandler? PropertyChanged;

		/// <summary>
		/// The caption (VS's ToolWindow.Title): the configuration's <see cref="ToolWindowConfiguration.Title"/> until the
		/// tool window sets another, which the IDE then shows. May be a <c>${res:...}</c> resource reference.
		/// </summary>
		public string Title {
			get => title ?? ToolWindowConfiguration.Title;
			protected set {
				if (value == null)
					throw new ArgumentNullException(nameof(value));
				if (title == value)
					return;
				title = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
			}
		}

		/// <summary>
		/// Called when the tool window's content becomes visible (VS's OnShowAsync), on the thread pool, in order with
		/// <see cref="OnHideAsync"/>. The first call follows <see cref="GetContentAsync"/>.
		/// </summary>
		public virtual Task OnShowAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		/// <summary>Called when the tool window's content stops being visible (hidden, or a tab behind another); see <see cref="OnShowAsync"/>.</summary>
		public virtual Task OnHideAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		// One call per change of visibility, each after the previous one finished; an exception is reported, not thrown.
		// A hide before the first show is not a change: the window was never shown.
		internal Task NotifyVisibilityAsync(bool visible)
		{
			lock (visibilityGate) {
				if ((lastVisible ?? false) == visible)
					return lastVisibility;
				lastVisible = visible;
				lastVisibility = lastVisibility.ContinueWith(_ => RunVisibilityAsync(visible), CancellationToken.None,
					TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
				return lastVisibility;
			}
		}

		async Task RunVisibilityAsync(bool visible)
		{
			try {
				await (visible ? OnShowAsync(CancellationToken.None) : OnHideAsync(CancellationToken.None)).ConfigureAwait(false);
			} catch (Exception ex) {
				Extensibility.Host.ReportError(ex);
			}
		}

		/// <summary>The content, created once per tool window instance.</summary>
		public abstract Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken);

		/// <summary>Shows this tool window (VS's ToolWindow.ShowAsync); see <c>Shell().ShowToolWindowAsync</c>.</summary>
		public Task ShowAsync(bool activate, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync(GetType().FullName!, activate, cancellationToken);

		/// <summary>Hides this tool window (VS's ToolWindow.HideAsync); see <c>Shell().HideToolWindowAsync</c>.</summary>
		public Task HideAsync(CancellationToken cancellationToken)
			=> Extensibility.Shell().HideToolWindowAsync(GetType().FullName!, cancellationToken);
	}

	/// <summary>
	/// A piece of XAML as a data context value (VS's XamlFragment): where a <c>ContentControl</c> or <c>ContentPresenter</c>
	/// of a <see cref="RemoteUserControl"/> shows it, the IDE parses it into elements. Like the control's own XAML it may
	/// use only the IDE's UI framework types.
	/// </summary>
	public sealed class XamlFragment
	{
		public XamlFragment(string xaml)
		{
			Xaml = xaml ?? throw new ArgumentNullException(nameof(xaml));
		}

		/// <summary>
		/// XAML given as an object, as VS's <c>XamlFragment(object)</c> takes it when read from serialized data: a string, or a
		/// JSON string value (<see cref="System.Text.Json.JsonElement"/>). Anything else is refused, since the IDE parses
		/// only XAML text and never loads extension types.
		/// </summary>
		public XamlFragment(object xaml)
			: this(xaml switch {
				null => throw new ArgumentNullException(nameof(xaml)),
				string text => text,
				System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } element => element.GetString()!,
				_ => throw new ArgumentException("XAML must be given as text, not " + xaml.GetType() + ".", nameof(xaml)),
			})
		{
		}

		public string Xaml { get; }

		public override string ToString() => Xaml;
	}

	/// <summary>
	/// UI described as data: XAML the IDE parses and a data context it binds to. The XAML may use only the IDE's UI
	/// framework types and bindings; it never loads code from the extension. Out of process the IDE binds to a copy
	/// of the data context's object graph: objects implementing <see cref="INotifyPropertyChanged"/> (such as
	/// <see cref="NotifyPropertyChangedObject"/>), lists implementing <see cref="System.Collections.Specialized.INotifyCollectionChanged"/>
	/// (such as <c>ObservableCollection&lt;T&gt;</c>), plain values (strings, numbers, booleans; anything else as its
	/// text) and <see cref="AsyncCommand"/> properties, which run in the extension. Value properties are kept in sync
	/// both ways; objects and collections follow the extension's changes.
	/// </summary>
	public class RemoteUserControl : IDisposable
	{
		readonly string xaml;

		public RemoteUserControl(object dataContext, string xaml)
		{
			DataContext = dataContext ?? throw new ArgumentNullException(nameof(dataContext));
			this.xaml = xaml ?? throw new ArgumentNullException(nameof(xaml));
			ResourceDictionaries = new ResourceDictionaryCollection(GetType().Assembly);
		}

		public object DataContext { get; }

		/// <summary>
		/// The XAML the IDE parses: the control's own, with every <see cref="ResourceDictionaries"/> entry merged into
		/// its root's resources. A resource the control declares itself takes precedence; among the added dictionaries a
		/// later one wins a duplicate key.
		/// </summary>
		public string Xaml => ResourceDictionaries.Count == 0 ? xaml : ResourceDictionaryCollection.Merge(xaml, ResourceDictionaries);

		/// <summary>Resource dictionaries the control's XAML can use (VS's ResourceDictionaries); add them before the control is shown.</summary>
		public ResourceDictionaryCollection ResourceDictionaries { get; }

		/// <summary>The control's XAML (VS's GetXamlAsync): <see cref="Xaml"/> unless a subclass builds it differently.</summary>
		public virtual Task<string> GetXamlAsync(CancellationToken cancellationToken) => Task.FromResult(Xaml);

		/// <summary>
		/// Runs once, after the IDE first shows the control (VS's ControlLoadedAsync): the place to start work that
		/// only matters once the control is on screen.
		/// </summary>
		public virtual Task ControlLoadedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		int loaded;

		// The IDE's call: ControlLoadedAsync runs on the first one only.
		internal Task LoadOnceAsync(CancellationToken cancellationToken)
		{
			if (Interlocked.Exchange(ref loaded, 1) != 0)
				return Task.CompletedTask;
			try {
				return ControlLoadedAsync(cancellationToken);
			} catch (Exception ex) {
				// An override that throws before returning a task fails the task, as an async one would.
				return Task.FromException(ex);
			}
		}

		public virtual void Dispose()
		{
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		/// <summary>Releases the control's resources (VS's Dispose(bool)); <paramref name="disposing"/> is false from a finalizer.</summary>
		protected virtual void Dispose(bool disposing)
		{
		}
	}

	/// <summary>A data context base class with <see cref="INotifyPropertyChanged"/>.</summary>
	public abstract class NotifyPropertyChangedObject : INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler? PropertyChanged;

		protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
		{
			if (EqualityComparer<T>.Default.Equals(field, value))
				return false;
			field = value;
			RaiseNotifyPropertyChangedEvent(propertyName);
			return true;
		}

		protected void RaiseNotifyPropertyChangedEvent([CallerMemberName] string? propertyName = null)
			=> PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}

	/// <summary>
	/// A command of a data context. It runs one execution at a time, and only while <see cref="CanExecute"/> is true; a
	/// button bound to it is disabled otherwise and while an execution runs. Exceptions are passed to
	/// <see cref="Faulted"/> (the host reports them).
	/// </summary>
	public sealed class AsyncCommand : ICommand
	{
		readonly Func<object?, CancellationToken, Task> execute;
		int running;
		volatile bool canExecute = true;

		public AsyncCommand(Func<object?, CancellationToken, Task> execute)
		{
			this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
		}

		public event EventHandler? CanExecuteChanged;

		/// <summary>Receives an exception an execution threw.</summary>
		public event Action<Exception>? Faulted;

		/// <summary>Whether the command can run: set it to false to disable it. True by default.</summary>
		public bool CanExecute {
			get => canExecute;
			set {
				if (canExecute == value)
					return;
				canExecute = value;
				CanExecuteChanged?.Invoke(this, EventArgs.Empty);
			}
		}

		bool ICommand.CanExecute(object? parameter) => canExecute && Volatile.Read(ref running) == 0;

		void ICommand.Execute(object? parameter) => _ = ExecuteAsync(parameter, CancellationToken.None);

		/// <summary>
		/// Runs the command; returns at once, doing nothing, while another execution runs or while
		/// <see cref="CanExecute"/> is false.
		/// </summary>
		public async Task ExecuteAsync(object? parameter, CancellationToken cancellationToken)
		{
			if (!canExecute || Interlocked.Exchange(ref running, 1) != 0)
				return;
			CanExecuteChanged?.Invoke(this, EventArgs.Empty);
			try {
				// Back to where it was started: a button in the IDE's process asks for CanExecute at once, and only on its own thread
				await execute(parameter, cancellationToken).ConfigureAwait(true);
			} catch (Exception ex) {
				if (Faulted is null)
					throw;
				Faulted(ex);
			} finally {
				Volatile.Write(ref running, 0);
				CanExecuteChanged?.Invoke(this, EventArgs.Empty);
			}
		}
	}

	public static class ToolWindowsShellExtensions
	{
		/// <summary>Shows the tool window of type <typeparamref name="T"/>, creating it the first time.</summary>
		public static Task ShowToolWindowAsync<T>(this Shell.ShellExtensibility shell, bool activate, CancellationToken cancellationToken) where T : ToolWindow
		{
			if (shell == null)
				throw new ArgumentNullException(nameof(shell));
			return shell.ShowToolWindowAsync(typeof(T).FullName!, activate, cancellationToken);
		}

		/// <summary>Hides the tool window of type <typeparamref name="T"/>.</summary>
		public static Task HideToolWindowAsync<T>(this Shell.ShellExtensibility shell, CancellationToken cancellationToken) where T : ToolWindow
		{
			if (shell == null)
				throw new ArgumentNullException(nameof(shell));
			return shell.HideToolWindowAsync(typeof(T).FullName!, cancellationToken);
		}
	}
}
