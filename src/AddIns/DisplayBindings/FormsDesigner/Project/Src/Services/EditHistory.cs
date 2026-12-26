#nullable enable
using System;
using System.Collections.Generic;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The undo and redo steps of a designer, each with all documents of its time. When something was changed elsewhere since, such
	/// as code that the user typed, a step must not take that back: the steps get the changed documents, as far as that is possible.</summary>
	/// <param name="carry">The documents of the first state with what was changed elsewhere, when the step is between the first and the second
	/// state; null when the step cannot be taken any more. The last argument tells whether the step goes back.</param>
	sealed class EditHistory<T>(Func<T, T, bool> same, Func<T, T, bool> canCarry, Func<T, T, T, bool, T?> carry) where T : class
	{
		readonly Stack<T> undo = new();
		readonly Stack<T> redo = new();
		/// <summary>The documents as the last edit or step left them.</summary>
		T? last;

		public bool CanUndo => undo.Count > 0;
		public bool CanRedo => redo.Count > 0;

		/// <summary>Compares with the documents as they are now, and brings the steps in line when they changed elsewhere.</summary>
		public void Meet(T current)
		{
			if (last == null || same(current, last)) return;
			var possible = canCarry(last, current);
			Carry(undo, true);
			Carry(redo, false);
			last = current;

			void Carry(Stack<T> steps, bool back)
			{
				var kept = new List<T>();
				var from = last!;
				foreach (var documents in steps) {
					if (!possible || carry(documents, from, current, back) is not { } carried) break;
					kept.Add(carried);
					from = documents;
				}
				steps.Clear();
				for (int i = kept.Count - 1; i >= 0; i--)
					steps.Push(kept[i]);
			}
		}

		/// <summary>Whether the new text is the old one with something put in at one place.</summary>
		public static bool OnlyAdds(string old, string text)
		{
			var start = 0;
			while (start < old.Length && start < text.Length && old[start] == text[start]) start++;
			return text.Length >= old.Length && text.EndsWith(old.Substring(start), StringComparison.Ordinal);
		}

		/// <summary>False for an edit that changed nothing, such as a double click on a button that has its handler: it is no step.</summary>
		public bool Add(T before, T after)
		{
			Meet(before);
			if (same(after, before)) {
				last = after;
				return false;
			}
			undo.Push(before);
			redo.Clear();
			last = after;
			return true;
		}

		/// <summary>The documents of the next step, or null when there is none from <paramref name="current"/>.</summary>
		public T? Next(bool isRedo, T current)
		{
			Meet(current);
			return (isRedo ? redo : undo).TryPeek(out var documents) ? documents : null;
		}

		/// <summary>The step of <see cref="Next"/> was taken.</summary>
		public void Step(bool isRedo, T before, T after)
		{
			(isRedo ? redo : undo).Pop();
			(isRedo ? undo : redo).Push(before);
			last = after;
		}
	}
}
