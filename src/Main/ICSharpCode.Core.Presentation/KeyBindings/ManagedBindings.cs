using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Rebuilds the key bindings of one input handler (a list that belongs to one editor) from the bindings it was created with and the user's overrides.
	/// The original bindings may be shared and frozen, so they are only ever removed from, and added back to, the list: never changed. Pure of any application
	/// state, so it can be tested. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	public static class ManagedBindings
	{
		/// <param name="bindings">The handler's live list; it is changed.</param>
		/// <param name="originals">The bindings the handler had before any override, in order.</param>
		/// <param name="added">The bindings an earlier call added (removed first); it is updated to the ones added now.</param>
		/// <param name="keyOf">The command key of a binding's command; null when the command is not managed (the binding is then never touched, even if the list's owner removed it).</param>
		/// <param name="hasOverride">Whether the user gave the command an override (a gesture, or "none").</param>
		/// <param name="resolve">The gesture the command has now; null for "no shortcut".</param>
		public static void Rebuild(ICollection<InputBinding> bindings, IReadOnlyList<InputBinding> originals, List<InputBinding> added,
		                           Func<ICommand, string> keyOf, Func<string, bool> hasOverride, Func<string, KeyGesture> resolve)
		{
			if (resolve == null) throw new ArgumentNullException("resolve");
			Rebuild(bindings, originals, added, keyOf, hasOverride, key => {
				KeyGesture gesture = resolve(key);
				return gesture == null ? new KeyGesture[0] : new[] { gesture };
			});
		}

		/// <summary>As the other overload, for a command with several gestures: one binding for each.</summary>
		/// <param name="resolveAll">The gestures the command has now, in order; empty for "no shortcut".</param>
		public static void Rebuild(ICollection<InputBinding> bindings, IReadOnlyList<InputBinding> originals, List<InputBinding> added,
		                           Func<ICommand, string> keyOf, Func<string, bool> hasOverride, Func<string, IReadOnlyList<KeyGesture>> resolveAll)
		{
			if (bindings == null) throw new ArgumentNullException("bindings");
			if (originals == null) throw new ArgumentNullException("originals");
			if (added == null) throw new ArgumentNullException("added");
			foreach (InputBinding previous in added)
				bindings.Remove(previous);
			added.Clear();
			var replaced = new HashSet<string>();
			foreach (InputBinding original in originals) {
				string key = original is KeyBinding ? keyOf(original.Command) : null;
				if (key == null)
					continue; // not managed: whoever owns the list may have changed or removed it since, and it stays as it is
				if (!hasOverride(key)) {
					if (!bindings.Contains(original))
						bindings.Add(original);
					continue;
				}
				bindings.Remove(original);
				if (!replaced.Add(key))
					continue; // the command's new bindings are added once, however many original ones it had
				foreach (KeyGesture gesture in resolveAll(key) ?? new KeyGesture[0]) { // none: "no shortcut"
					var binding = new KeyBinding(original.Command, gesture); // the gesture itself: it knows AltGr
					bindings.Add(binding);
					added.Add(binding);
				}
			}
		}
	}
}
