using System;
using System.Collections.Concurrent;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The run-time states extension commands set (<c>Command.SetEnabledState</c>, <c>SetVisibilityState</c>,
	/// <c>ToggleCommand.IsChecked</c>), by command type full name, whether the command runs in the IDE or in an add-in
	/// host process. Menus read them through <see cref="ExtensionCommandStateConditionEvaluator"/> and the command adapter.
	/// </summary>
	public static class ExtensionCommandStates
	{
		static readonly ConcurrentDictionary<(string CommandType, CommandState State), bool> values
			= new ConcurrentDictionary<(string, CommandState), bool>();

		/// <summary>Raised by <see cref="RaiseChanged"/> (on the main thread in the IDE) with the command type full name.</summary>
		public static event Action<string> Changed;

		/// <summary>The state set for the command, or null when none is (an override cleared, or never checked).</summary>
		public static bool? Get(string commandType, CommandState state)
			=> values.TryGetValue((commandType, state), out bool value) ? value : null;

		/// <summary>
		/// Records a state; null removes it. True asks the caller to call <see cref="RaiseChanged"/> afterwards, on the main
		/// thread; false means that nothing changed. <see cref="CommandState.Checked"/> always gives true: a check box has
		/// already changed its own mark when it was clicked, and a <see cref="MainThreadToggleCommand"/> may have another
		/// state for each owner, so the same value can still be news.
		/// </summary>
		public static bool Set(string commandType, CommandState state, bool? value)
		{
			if (commandType == null)
				throw new ArgumentNullException(nameof(commandType));
			lock (values) {
				bool changed = Get(commandType, state) != value;
				if (value is bool set)
					values[(commandType, state)] = set;
				else
					values.TryRemove((commandType, state), out _);
				return changed || state == CommandState.Checked;
			}
		}

		/// <summary>
		/// Tells the command's adapters (its check boxes) and asks WPF to re-query every command, which makes the main menu
		/// and toolbars evaluate their conditions again.
		/// </summary>
		public static void RaiseChanged(string commandType)
		{
			Changed?.Invoke(commandType);
			System.Windows.Input.CommandManager.InvalidateRequerySuggested();
		}
	}

	/// <summary>
	/// Evaluates <c>&lt;Condition name="ExtensionCommandState" command="Type.FullName" state="Enabled" value="True"/&gt;</c>,
	/// which the OpenDevelop.Extensibility build wraps around each command's items: <c>value</c> True or False matches that
	/// state, Set matches any state (an override is in effect).
	/// </summary>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public sealed class ExtensionCommandStateConditionEvaluator : IConditionEvaluator
#pragma warning restore OD0001
	{
		static readonly ConcurrentDictionary<string, bool> shown = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

		/// <summary>
		/// Called once per command type, with the type, the first time a menu evaluates one of its state conditions (the IDE
		/// sets it to load the command's in-process extension, so its commands set their states before they are clicked).
		/// </summary>
		public static Action<Type> CommandShown { get; set; }

		public bool IsValid(object parameter, Condition condition)
		{
			if (condition == null)
				throw new ArgumentNullException(nameof(condition));
			NotifyShown(condition);
			return Matches(condition.Properties["command"], condition.Properties["state"], condition.Properties["value"]);
		}

		static void NotifyShown(Condition condition)
		{
			Action<Type> commandShown = CommandShown;
			string commandType = condition.Properties["command"];
			if (commandShown == null || string.IsNullOrEmpty(commandType) || condition.AddIn == null || !shown.TryAdd(commandType, true))
				return;
			try {
				Type type = condition.AddIn.FindType(commandType);
				if (type != null)
					commandShown(type);
			} catch (Exception ex) {
				LoggingService.Warn("Could not load extension command " + commandType, ex);
			}
		}

		/// <summary>The condition's test, by its attributes; a malformed one never matches.</summary>
		public static bool Matches(string commandType, string stateName, string value)
		{
			if (string.IsNullOrEmpty(commandType) || !Enum.TryParse(stateName, out CommandState state) || !Enum.IsDefined(state))
				return false;
			bool? current = ExtensionCommandStates.Get(commandType, state);
			if (string.Equals(value, "Set", StringComparison.OrdinalIgnoreCase))
				return current.HasValue;
			return bool.TryParse(value, out bool expected) && current == expected;
		}
	}
}
