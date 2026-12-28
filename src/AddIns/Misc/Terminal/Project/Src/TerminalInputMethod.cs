using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using LeXtudio.UI.Text.Core;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// The input method of a terminal on native Wayland, through TextCore. WPF's own serves only its text boxes: it knows
	/// neither that the terminal takes text nor where its cursor is, and nothing can be composed there. Other
	/// systems keep what they had.
	/// </summary>
	sealed class TerminalInputMethod
	{
		readonly TerminalView view;
		CoreTextEditContext context;
		Window attached, refused; // the window of the context; one whose desktop has no input method for it

		public TerminalInputMethod(TerminalView view)
		{
			this.view = view;
			// A pad that is docked elsewhere is unloaded and loaded again, and its focus does not always change.
			view.Unloaded += delegate { Leave(); };
			view.Loaded += delegate {
				if (view.IsKeyboardFocused)
					Enter();
			};
		}

		/// <summary>What is being composed; it is not sent to the program before the input method has finished.</summary>
		public string Composition { get; private set; } = "";

		/// <summary>The terminal has got the keyboard focus.</summary>
		public void Enter()
		{
			if (context != null || !OperatingSystem.IsLinux() || WindowOfView is not { } window || window == refused
			    || !WaylandWindow.TryGetSurface(window, out nint display, out nint surface))
				return;
			var newContext = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
			if (!newContext.AttachToWaylandSurface(display, surface)) {
				newContext.Dispose();
				refused = window;
				return;
			}
			context = newContext;
			attached = window;
			context.IsTextPredictionEnabled = false;
			context.TextUpdating += OnTextUpdating;
			context.CompositionCompleted += OnCompositionCompleted;
			// The compositor has one state for the whole program: WPF's text box, if it had the focus, has to let go first.
			WaylandWindow.UpdateInputMethodsOfWpf();
			UpdateCaret();
			context.NotifyFocusEnter();
		}

		/// <summary>The terminal has lost the keyboard focus: what was being composed is dropped.</summary>
		public void Leave()
		{
			if (context == null)
				return;
			context.TextUpdating -= OnTextUpdating;
			context.CompositionCompleted -= OnCompositionCompleted;
			// Disposing alone leaves the input method on, and it would take the keys of the next element.
			context.NotifyFocusLeave();
			context.Dispose();
			context = null;
			attached = null;
			Show("");
		}

		/// <summary>
		/// Tells the input method where the cursor is, for its list of candidates. Connects first where that is still to do:
		/// a pad that is docked elsewhere can have the focus before its new window has a surface.
		/// </summary>
		public void Update()
		{
			if (!view.IsKeyboardFocused || WindowOfView is not { } window)
				return;
			if (context != null && attached != window)
				Leave();
			if (context == null)
				Enter();
			else
				UpdateCaret();
		}

		// GetWindow follows the logical parents, and those of a floating pad lead to the main window, whose surface never
		// gets the input meant for the floating one.
		Window WindowOfView => PresentationSource.FromVisual(view)?.RootVisual as Window ?? Window.GetWindow(view);

		void UpdateCaret()
		{
			if (!attached.IsAncestorOf(view))
				return;
			var caret = view.TransformToAncestor(attached).TransformBounds(view.CursorBounds);
			context.NotifyCaretRectChanged(caret.X, caret.Y, caret.Width, caret.Height, 1); // logical at every scale
		}

		// The context's document is only the text being composed, which each update replaces as a whole.
		void OnTextUpdating(CoreTextEditContext sender, CoreTextTextUpdatingEventArgs e) => Show(e.NewText);

		// Comes after the final text as well as after a composition that was given up, whose text is empty then.
		void OnCompositionCompleted(CoreTextEditContext sender, CoreTextCompositionCompletedEventArgs e)
		{
			string text = Composition;
			Show("");
			sender.NotifySelectionChanged(new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = 0 });
			view.TypeText(text);
		}

		void Show(string text)
		{
			if (Composition == text)
				return;
			Composition = text;
			view.InvalidateVisual();
		}

		/// <summary>What OpenAvalon has no public member for; without it there is no composing, as before.</summary>
		static class WaylandWindow
		{
			const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

			static readonly MethodInfo tryGetActiveHost = Type.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation, OpenAvalon.Wpf", false)
				?.GetMethod("TryGetActiveHost", AnyStatic);
			static readonly PropertyInfo silkWindow = tryGetActiveHost?.GetParameters()[1].ParameterType.GetElementType()?.GetProperty("SilkWindow");
			static readonly MethodInfo updateAll = Type.GetType("System.Windows.Media.ProGPU.Platform.TextCoreTextInput, OpenAvalon.Desktop", false)
				?.GetMethod("UpdateAll", AnyStatic, null, Type.EmptyTypes, null);

			/// <summary>The <c>wl_display*</c> and <c>wl_surface*</c> of a window; false for every other kind of window.</summary>
			public static bool TryGetSurface(Window window, out nint display, out nint surface)
			{
				display = surface = 0;
				if (silkWindow == null || updateAll == null)
					return false;
				try {
					object[] args = { window, null };
					if (!(bool)tryGetActiveHost.Invoke(null, args) || args[1] == null)
						return false;
					// IWindow.Native.Wayland of Silk.NET: (nint Display, nint Surface)?
					var native = Property(silkWindow.PropertyType, "Native");
					if (native?.GetValue(silkWindow.GetValue(args[1])) is not { } handles
					    || Property(native.PropertyType, "Wayland")?.GetValue(handles) is not ITuple { Length: 2 } wayland)
						return false;
					display = (nint)wayland[0];
					surface = (nint)wayland[1];
					return display != 0 && surface != 0;
				} catch (Exception ex) {
					ICSharpCode.Core.LoggingService.Warn("Terminal: no input method", ex);
					return false;
				}
			}

			/// <summary>Has WPF's input methods look at the keyboard focus now instead of at the next turn of the loop.</summary>
			public static void UpdateInputMethodsOfWpf()
			{
				try {
					updateAll.Invoke(null, null);
				} catch (TargetInvocationException ex) {
					ICSharpCode.Core.LoggingService.Warn("Terminal: WPF's input method", ex); // it looks again by itself
				}
			}

			// GetProperty does not search the interfaces an interface inherits from.
			static PropertyInfo Property(Type type, string name)
				=> type.GetProperty(name) ?? type.GetInterfaces().Select(parent => parent.GetProperty(name)).FirstOrDefault(property => property != null);
		}
	}
}
