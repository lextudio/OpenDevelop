using System.Collections.Generic;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// <c>${Key:Build}</c> in a text is the shortcut the command has now, in the chosen key scheme and with the user's changes. For texts that tell the reader which
	/// key to press. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	public sealed class ShortcutTagProvider : IStringTagProvider
	{
		public const string Prefix = "Key";

		const string Project = "class:ICSharpCode.SharpDevelop.Project.Commands.";

		/// <summary>The short names a text can use.</summary>
		public static readonly IReadOnlyDictionary<string, string> Commands = new Dictionary<string, string> {
			{ "Build", Project + "Build" },
			{ "Start", Project + "StartDebuggingCommand" },
			{ "StartWithoutDebugging", Project + "ExecuteWithoutDebugger" },
			{ "Continue", Project + "ContinueDebuggingCommand" },
			{ "Stop", Project + "StopDebuggingCommand" },
			{ "StepOver", Project + "StepDebuggingCommand" },
			{ "StepInto", Project + "StepIntoDebuggingCommand" },
			{ "Breakpoint", Project + "ToggleBreakpointCommand" },
			{ "GoTo", "class:ICSharpCode.SharpDevelop.Editor.Commands.GotoLineNumber" },
		};

		readonly KeyBindingService service;

		/// <param name="service">Null: the one of the running application.</param>
		public ShortcutTagProvider(KeyBindingService service = null)
		{
			this.service = service;
		}

		public string ProvideString(string tag, StringTagPair[] customTags)
		{
			string commandKey;
			if (!Commands.TryGetValue(tag, out commandKey))
				return null;
			ShortcutGesture shortcut = (service ?? KeyBindingService.Default).ResolveShortcut(commandKey, null);
			return shortcut != null ? shortcut.ToDisplayText() : ExternalCommand.Localize("Dialog.Options.IDEOptions.Keyboard.None", "(none)");
		}
	}
}
