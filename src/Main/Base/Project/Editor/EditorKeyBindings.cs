using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using ICommand = System.Windows.Input.ICommand;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// The text editors' own editing and caret commands as keyboard shortcut commands (key <c>editor:EditingCommands.Backspace</c>), and the
	/// application of the user's overrides to every open editor. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	/// <remarks>
	/// AvalonEdit adds its key bindings as FROZEN <see cref="KeyBinding"/>s shared by all editors, but each editor's handler lists
	/// (<c>DefaultInputHandler.Editing.InputBindings</c>, <c>CaretNavigation.InputBindings</c>) are its own and can be changed: this is what
	/// <c>CodeEditorView</c> already does for Tab. A binding whose command is not one of the framework's routed commands (that Tab one) is not managed here.
	/// </remarks>
	public static class EditorKeyBindings
	{
		public const string KeyPrefix = "editor:";
		public const string Scope = "Text editor";

		/// <summary>What an editor had before any override: per handler list its original bindings, and the bindings this class added.</summary>
		sealed class EditorState
		{
			public readonly List<HandlerList> Lists = new List<HandlerList>();
		}

		sealed class HandlerList
		{
			public ICollection<InputBinding> Bindings;
			public List<InputBinding> Originals;
			public readonly List<InputBinding> Added = new List<InputBinding>();
		}

		/// <summary>
		/// Commands that put text into the document or move between its fields: removing their key would leave the editor unable to type a line break or indent,
		/// and the page could not warn about it, so they stay as AvalonEdit has them (like the Tab binding for snippets).
		/// </summary>
		static readonly HashSet<string> Unmanaged = new HashSet<string> {
			KeyPrefix + "EditingCommands.EnterParagraphBreak", KeyPrefix + "EditingCommands.EnterLineBreak",
			KeyPrefix + "EditingCommands.TabForward", KeyPrefix + "EditingCommands.TabBackward"
		};

		static readonly ConditionalWeakTable<TextArea, EditorState> states = new ConditionalWeakTable<TextArea, EditorState>();
		static readonly List<WeakReference<TextArea>> live = new List<WeakReference<TextArea>>();
		static KeyBindingService subscribedTo;
		static Dictionary<string, ExternalCommand> described;

		/// <summary>The key of a framework command (<c>editor:EditingCommands.Backspace</c>), null for anything else; what the DevFlow action reports.</summary>
		public static string KeyFor(ICommand command)
		{
			var routed = command as RoutedUICommand;
			if (routed == null || routed.OwnerType == null || string.IsNullOrEmpty(routed.Name))
				return null;
			return KeyPrefix + routed.OwnerType.Name + "." + routed.Name;
		}

		static IEnumerable<ICollection<InputBinding>> HandlerLists(TextArea textArea)
		{
			yield return textArea.DefaultInputHandler.CaretNavigation.InputBindings;
			yield return textArea.DefaultInputHandler.Editing.InputBindings;
		}

		/// <summary>
		/// The commands for the Keyboard page, read from the bindings a fresh editor has (so they follow the AvalonEdit version in use). Creates and caches a real
		/// <see cref="TextArea"/>, so it must run on the UI thread (the page does); a failure is logged by the registry and the page then has no editor commands.
		/// </summary>
		public static IEnumerable<ExternalCommand> Describe()
		{
			return Described().Values
				.Append(new ExternalCommand(DeleteLineKey, ExternalCommand.Localize("Dialog.Options.IDEOptions.Keyboard.Editor.DeleteLine", "Delete Line"), Scope, Scope, DeleteLineGesture))
				.Append(new ExternalCommand(QuickActionsKey, QuickActionsName, Scope, Scope, QuickActionsGesture));
		}

		public const string DeleteLineKey = KeyPrefix + "AvalonEditCommands.DeleteLine";
		const string DeleteLineGesture = "Ctrl+D";

		/// <summary>
		/// AvalonEdit's commands that carry their key themselves (<see cref="RoutedCommand.InputGestures"/>), for all editors at once: the editor would run them before
		/// the main window sees the key, whatever the Keyboard page says.
		/// </summary>
		static void ApplyToRoutedCommands()
		{
			SetGestures(AvalonEditCommands.DeleteLine, KeyBindingService.Default.ResolveStrokes(DeleteLineKey, DeleteLineGesture));
			// The command of the editor's menu, which does the same, is the one on the page. It also matches keys with Alt itself, because of AltGr.
			SetGestures(AvalonEditCommands.IndentSelection, KeyBindingService.Default.ResolveStrokes("class:ICSharpCode.SharpDevelop.Editor.Commands.IndentSelection", "Ctrl+I")
				.Where(gesture => (gesture.Modifiers & ModifierKeys.Alt) == 0));
		}

		static void SetGestures(RoutedCommand command, IEnumerable<KeyGesture> gestures)
		{
			command.InputGestures.Clear();
			foreach (KeyGesture gesture in gestures)
				command.InputGestures.Add(gesture);
		}

		/// <summary>The command that opens the light bulb at the caret. The editor matches its key itself, because it is no routed command.</summary>
		public const string QuickActionsKey = KeyPrefix + "QuickActions";
		public const string QuickActionsGesture = "Ctrl+T";

		/// <summary>The text of the bulb without the key that it names at its end.</summary>
		static string QuickActionsName => System.Text.RegularExpressions.Regex.Replace(
			ExternalCommand.Localize("AvalonEdit.ContextActions.AvailableActions", "Available actions"), @"\s*[(\uFF08][^()\uFF08\uFF09]*\+\s*T\s*[)\uFF09]\s*$", "");

		/// <summary>The tip of the bulb, with the key it has now.</summary>
		public static string QuickActionsTip {
			get {
				var shortcut = KeyBindingService.Default.ResolveShortcut(QuickActionsKey, QuickActionsGesture);
				return shortcut == null ? QuickActionsName : QuickActionsName + " (" + shortcut.ToDisplayText() + ")";
			}
		}

		/// <summary>Whether the key press asks for the light bulb. An input method may have seen the key first.</summary>
		public static bool IsQuickActions(KeyEventArgs e)
		{
			var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
			return KeyBindingService.Default.Matches(QuickActionsKey, QuickActionsGesture, key, Keyboard.Modifiers);
		}

		static Dictionary<string, ExternalCommand> Described()
		{
			if (described != null)
				return described;
			var result = new Dictionary<string, ExternalCommand>();
			var prototype = new TextArea();
			foreach (ICollection<InputBinding> list in HandlerLists(prototype)) {
				foreach (KeyBinding binding in list.OfType<KeyBinding>()) {
					string key = KeyFor(binding.Command);
					// Enter and Return both exist for one command: the first gesture is the one shown
					if (key == null || Unmanaged.Contains(key) || result.ContainsKey(key))
						continue;
					var routed = (RoutedUICommand)binding.Command;
					string name = string.IsNullOrWhiteSpace(routed.Text) || routed.Text == routed.Name ? ExternalCommand.Humanize(routed.Name) : routed.Text;
					name = ExternalCommand.Localize(routed.Name == "Delete" ? "Global.Delete" : "Dialog.Options.IDEOptions.Keyboard.Editor." + routed.Name, name);
					string gesture = new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(binding.Key, binding.Modifiers));
					result[key] = new ExternalCommand(key, name, Scope, Scope, gesture);
				}
			}
			described = result;
			return result;
		}

		/// <summary>
		/// Called for each AvalonEdit editor when it is created: remembers its bindings and applies the overrides. Call it AFTER any change the owner makes to the
		/// handler lists (like the snippet Tab binding of <c>CodeEditorView</c>), because the bindings of that moment are the originals a rebuild puts back.
		/// </summary>
		public static void Attach(TextArea textArea)
		{
			if (textArea == null)
				throw new ArgumentNullException("textArea");
			EditorState existing;
			if (states.TryGetValue(textArea, out existing))
				return; // already attached: a second snapshot would take the overridden state for the originals and a reset could not bring them back
			var state = new EditorState();
			foreach (ICollection<InputBinding> list in HandlerLists(textArea))
				state.Lists.Add(new HandlerList { Bindings = list, Originals = list.OfType<InputBinding>().ToList() });
			states.Add(textArea, state);
			live.Add(new WeakReference<TextArea>(textArea));
			var service = KeyBindingService.Default;
			if (subscribedTo != service) { // another one only in tests
				subscribedTo = service;
				service.Changed += delegate { ApplyToAll(); };
			}
			ApplyToRoutedCommands();
			Apply(textArea);
		}

		static void ApplyToAll()
		{
			ApplyToRoutedCommands();
			live.RemoveAll(w => { TextArea t; return !w.TryGetTarget(out t); });
			foreach (var weak in live.ToArray()) {
				TextArea textArea;
				if (!weak.TryGetTarget(out textArea))
					continue;
				var dispatcher = textArea.Dispatcher;
				if (dispatcher.CheckAccess())
					Apply(textArea);
				else if (dispatcher.HasShutdownStarted)
					live.Remove(weak);
				else
					dispatcher.BeginInvoke(new Action(() => Apply(textArea)));
			}
		}

		/// <summary>Rebuilds the managed bindings of one editor from its original ones and the current overrides.</summary>
		public static void Apply(TextArea textArea)
		{
			EditorState state;
			if (!states.TryGetValue(textArea, out state))
				return;
			var defaults = Described();
			var service = KeyBindingService.Default;
			foreach (HandlerList view in state.Lists) {
				ManagedBindings.Rebuild(view.Bindings, view.Originals, view.Added,
					command => { string key = KeyFor(command); return key != null && defaults.ContainsKey(key) ? key : null; },
					key => service.Overrides.ContainsKey(key),
					key => service.ResolveStrokes(key, defaults[key].DefaultGesture));
			}
		}
	}

	/// <summary>Registers the text editor's commands with the Keyboard page at startup.</summary>
	[Contribution]
	public sealed class RegisterEditorKeyCommandsCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("Register the text editor's keyboard shortcuts") {
			RunAtStartup = true,
		};

		protected override void Run(IClientContext context) => ExternalCommands.Register(EditorKeyBindings.Describe);
	}
}
