#nullable enable
using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.Editor.CodeCompletion
{
	/// <summary>Finds the letters of a name that the typed word stands for, by the rules the completion list filters with.</summary>
	public static class CompletionMatch
	{
		public static IReadOnlyList<(int Start, int Length)> Find(string name, string? typed)
		{
			if (string.IsNullOrEmpty(typed))
				return Array.Empty<(int, int)>();
			int at = name.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
			// One or two letters are the first ones of the name's words before they are any others; the start of the name comes first.
			if (at == 0 || at > 0 && typed.Length > 2)
				return new[] { (at, typed.Length) };
			return FindWordStarts(name, typed) ?? (at > 0 ? new[] { (at, typed.Length) } : Array.Empty<(int, int)>());
		}

		static IReadOnlyList<(int Start, int Length)>? FindWordStarts(string name, string typed)
		{
			var found = new List<(int, int)>();
			for (int i = 0; i < name.Length && found.Count < typed.Length; i++) {
				if (i > 0 && !char.IsUpper(name[i]))
					continue;
				if (char.ToUpperInvariant(name[i]) != char.ToUpperInvariant(typed[found.Count]))
					return null;
				found.Add((i, 1));
			}
			return found.Count == typed.Length ? found : null;
		}
	}
}
