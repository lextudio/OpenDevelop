using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>A key scheme: a set of shortcuts to choose as a whole. The user can change every one of them; the changes belong to the scheme.</summary>
	public sealed class KeyBindingScheme
	{
		/// <param name="basedOn">For a scheme of the user: the scheme of the IDE it starts from. Null for a scheme of the IDE.</param>
		/// <param name="overrides">What the user changed in it: command key -> gesture text, an empty text meaning "no shortcut".</param>
		public KeyBindingScheme(string id, string basedOn = null, IReadOnlyDictionary<string, string> overrides = null)
		{
			if (string.IsNullOrWhiteSpace(id))
				throw new ArgumentException("A scheme needs a name.", "id");
			Id = id;
			BasedOn = basedOn;
			Overrides = overrides ?? new Dictionary<string, string>();
		}

		/// <summary>What the file stores; for a scheme of the user this is the name the user gave it.</summary>
		public string Id { get; private set; }
		public string BasedOn { get; private set; }
		public IReadOnlyDictionary<string, string> Overrides { get; private set; }

		public bool IsBuiltIn { get { return BasedOn == null; } }

		/// <summary>The scheme of the IDE whose keys apply where the user changed nothing.</summary>
		public string BaseId { get { return BasedOn ?? Id; } }
	}

	/// <summary>
	/// The key schemes that come with the IDE. The keys in the .addin manifests ARE the scheme "SharpDevelop"; the others name only the commands whose keys
	/// differ from it. A command without a key in the other program keeps the one it has, unless that key means something else there.
	/// doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	public static class KeyBindingSchemes
	{
		public const string VisualStudio = "VisualStudio";
		public const string SharpDevelop = "SharpDevelop";
		public const string Rider = "Rider";

		/// <summary>The scheme of a user who never chose one.</summary>
		public const string DefaultId = VisualStudio;

		public static IReadOnlyList<string> BuiltIn { get; } = new[] { VisualStudio, SharpDevelop, Rider };

		public static bool IsBuiltIn(string id)
		{
			return BuiltIn.Contains(id);
		}

		/// <summary>The names of the products, which no language translates; a scheme of the user has its own name.</summary>
		public static string DisplayName(string id)
		{
			return id == VisualStudio ? "Visual Studio" : id;
		}

		/// <summary>The keys of a scheme of the IDE where they differ from the manifests (an empty text means "no shortcut"); null for another name.</summary>
		public static IReadOnlyDictionary<string, string> KeysOf(string id)
		{
			switch (id) {
				case VisualStudio: return visualStudio;
				case SharpDevelop: return sharpDevelop;
				case Rider: return rider;
				default: return null;
			}
		}

		const string Commands = "class:ICSharpCode.SharpDevelop.Commands.";
		const string Project = "class:ICSharpCode.SharpDevelop.Project.Commands.";
		const string Editor = "class:ICSharpCode.SharpDevelop.Editor.Commands.";
		const string Bookmarks = "class:ICSharpCode.SharpDevelop.Editor.Bookmarks.";
		const string AvalonEdit = "class:ICSharpCode.AvalonEdit.AddIn.";
		const string Debugger = "class:Debugger.AddIn.";
		const string Search = "class:SearchAndReplace.";
		const string DebuggerPads = "pad:ICSharpCode.SharpDevelop.Gui.Pads.";

		static readonly Dictionary<string, string> sharpDevelop = new Dictionary<string, string>();

		// https://learn.microsoft.com/visualstudio/ide/default-keyboard-shortcuts-in-visual-studio, the profile "General"
		static readonly Dictionary<string, string> visualStudio = new Dictionary<string, string> {
			{ Project + "Build", "Ctrl+Shift+B" },
			{ Project + "BuildProject", "Ctrl+B" },
			{ Project + "AbortBuild", "Ctrl+Cancel; Pause" },
			{ Project + "ToggleBreakpointCommand", "F9" },
			{ Project + "AttachToProcessCommand", "Ctrl+Alt+P" },
			{ Project + "BreakDebuggingCommand", "Ctrl+Alt+Cancel" },
			{ Editor + "GoToDefinition", "F12" },
			{ Editor + "FindReferencesCommand", "Shift+F12" },
			{ Editor + "GotoLineNumber", "Ctrl+G; Ctrl+OemComma" },
			{ Editor + "GoToMatchingBrace", "Ctrl+OemCloseBrackets" },
			{ Editor + "RenameSymbolCommand", "Ctrl+R, Ctrl+R" },
			{ Editor + "ReformatSelection", "Ctrl+K, Ctrl+D; Ctrl+K, Ctrl+F" },
			{ Editor + "CommentRegion", "Ctrl+K, Ctrl+C; Ctrl+K, Ctrl+U; Ctrl+OemQuestion" },
			{ "editor:QuickActions", "Ctrl+OemPeriod; Ctrl+T" },
			{ AvalonEdit + "Commands.SurroundWithCommand", "Ctrl+K, Ctrl+S" },
			{ AvalonEdit + "Commands.ToggleFolding", "Ctrl+M, Ctrl+M" },
			{ AvalonEdit + "Commands.ToggleAllFoldings", "Ctrl+M, Ctrl+L" },
			{ AvalonEdit + "Commands.ShowDefinitionsOnly", "Ctrl+M, Ctrl+O" },
			{ AvalonEdit + "ContextActions.FindBaseClassesOrMembers", "Alt+Home" },
			{ Bookmarks + "ToggleBookmark", "Ctrl+K, Ctrl+K" },
			{ Bookmarks + "NextBookmark", "Ctrl+K, Ctrl+N" },
			{ Bookmarks + "PrevBookmark", "Ctrl+K, Ctrl+P" },
			{ Bookmarks + "ClearBookmarks", "Ctrl+K, Ctrl+L" },
			{ Search + "Replace", "Ctrl+H; Ctrl+Shift+H" },
			{ Commands + "CloseFile", "Ctrl+F4; Ctrl+W" },
			{ Commands + "SelectNextWindow", "Ctrl+Tab; Ctrl+F6" },
			{ Commands + "SelectPrevWindow", "Ctrl+Shift+Tab; Ctrl+Shift+F6" },
			{ Commands + "ReloadFile", "" }, // Ctrl+Shift+U makes upper case there
			{ "pad:ProjectBrowser", "Ctrl+Alt+L" },
			{ "pad:SideBar", "Ctrl+Alt+X" },
			{ "pad:OutputPad", "Ctrl+Alt+O" },
			{ "pad:OutlinePad", "Ctrl+Alt+T" },
			{ "pad:ErrorList", "Ctrl+OemPipe, Ctrl+E" },
			{ "pad:TaskList", "Ctrl+OemPipe, Ctrl+T" },
			{ "pad:Bookmarks", "Ctrl+K, Ctrl+W" },
			{ "pad:ICSharpCode.GitAddIn.Workbench.ChangesToolWindow", "Ctrl+D0, Ctrl+G" },
			{ DebuggerPads + "BreakPointsPad", "Ctrl+Alt+B" },
			{ DebuggerPads + "CallStackPad", "Ctrl+Alt+C" },
			{ DebuggerPads + "ThreadsPad", "Ctrl+Alt+H" },
			{ DebuggerPads + "LoadedModulesPad", "Ctrl+Alt+U" },
		};

		// https://www.jetbrains.com/help/rider/Reference_Keyboard_Shortcuts_Index.html, the keymap "IntelliJ" on Windows and Linux.
		// Not taken over: Ctrl+Y for Delete Line. That command and Redo are built in and keep Ctrl+D and Ctrl+Y.
		static readonly Dictionary<string, string> rider = new Dictionary<string, string> {
			{ Project + "Build", "Ctrl+F9" },
			{ Project + "BuildProject", "" },
			{ Project + "Rebuild", "" },
			{ Project + "RebuildProject", "" },
			{ Project + "StartDebuggingCommand", "Shift+F9" },
			{ Project + "ContinueDebuggingCommand", "F9" },
			{ Project + "ExecuteWithoutDebugger", "Shift+F10" },
			{ Project + "StopDebuggingCommand", "Ctrl+F2" },
			{ Project + "StepDebuggingCommand", "F8" },
			{ Project + "StepIntoDebuggingCommand", "F7" },
			{ Project + "StepOutDebuggingCommand", "Shift+F8" },
			{ Project + "ToggleBreakpointCommand", "Ctrl+F8" },
			{ Project + "AttachToProcessCommand", "Ctrl+Alt+F5" },
			{ Debugger + "Service.StepIntoSpecificCommand", "Shift+F7" },
			{ Debugger + "RunToCursorCommand", "Alt+F9" },
			{ Debugger + "ForceRunToCursorCommand", "Ctrl+Alt+F9" },
			{ Debugger + "QuickWatchCommand", "Alt+F8; Ctrl+Alt+F8" },
			{ Editor + "GoToDefinition", "Ctrl+B" },
			{ Editor + "GoToTypeDefinitionCommand", "Ctrl+Shift+B" },
			{ Editor + "GoToImplementationCommand", "Ctrl+Alt+B" },
			{ Editor + "FindReferencesCommand", "Alt+F7" },
			{ Editor + "RenameSymbolCommand", "Shift+F6" },
			{ Editor + "GotoLineNumber", "Ctrl+G; Ctrl+N; Ctrl+Shift+N" },
			{ Editor + "GoToMatchingBrace", "Ctrl+Shift+M" },
			{ Editor + "ReformatSelection", "Ctrl+Alt+L" },
			{ Editor + "IndentSelection", "Ctrl+Alt+I" },
			{ "editor:QuickActions", "Alt+Return" },
			{ "class:CSharpBinding.SendToCSharpInteractiveCommand", "Ctrl+OemPipe" },
			{ "class:FSharpBinding.SendToFSharpInteractiveCommand", "Ctrl+OemPipe" },
			{ AvalonEdit + "Commands.SurroundWithCommand", "Ctrl+Alt+T" },
			{ AvalonEdit + "Commands.ToggleFolding", "Ctrl+OemPeriod" },
			{ AvalonEdit + "Commands.ToggleAllFoldings", "Ctrl+Shift+Subtract" },
			{ AvalonEdit + "ContextActions.FindBaseClassesOrMembers", "Ctrl+U" },
			{ Bookmarks + "ToggleBookmark", "F11" },
			{ Bookmarks + "NextBookmark", "" },
			{ Bookmarks + "PrevBookmark", "" },
			{ Search + "Replace", "Ctrl+R; Ctrl+Shift+R" },
			{ Commands + "CreateNewFile", "Ctrl+Alt+Insert" },
			{ Project + "CreateNewSolution", "" }, // Ctrl+Shift+N goes to a file there
			{ Commands + "ReloadFile", "" }, // Ctrl+Shift+U changes the case there
			{ Commands + "SelectNextWindow", "Alt+Right; Ctrl+Tab" },
			{ Commands + "SelectPrevWindow", "Alt+Left; Ctrl+Shift+Tab" },
			{ Commands + "OptionsCommand", "Ctrl+Alt+S" },
			{ "class:OpenDevelop.Terminal.ShowTerminalCommand", "Alt+F12" },
			{ "class:ICSharpCode.GitAddIn.ShowGitWorkbenchCommand", "Alt+D9" },
			{ "pad:Bookmarks", "Shift+F11" },
			{ "pad:ProjectBrowser", "Alt+D1" },
			{ "pad:ErrorList", "Alt+D6" },
			{ "pad:OutlinePad", "Alt+D7" },
			{ "pad:ICSharpCode.UnitTesting.UnitTestsPad", "Alt+Shift+D8" },
		};
	}
}
