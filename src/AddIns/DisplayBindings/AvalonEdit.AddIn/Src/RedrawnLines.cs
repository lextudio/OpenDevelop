using System;
using System.Collections.Generic;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Remembers what was drawn for each line of a text view as one number, so that new information about the whole
	/// document (the semantic tokens a language service sends after every edit) redraws only the lines it changes.
	/// Redrawing the view instead rebuilt every line on screen on each typed character
	/// (doc/technotes/avalonedit-performance.md).
	/// </summary>
	sealed class LineSignatureMap<TLine> where TLine : class
	{
		readonly Dictionary<TLine, long> drawn = new Dictionary<TLine, long>(ReferenceEqualityComparer.Instance);
		readonly int limit;

		/// <param name="limit">Past this many lines nothing is remembered until the next <see cref="TakeChanged"/>,
		/// which then reports <see cref="Overflowed"/>: the caller redraws everything, as it did before.</param>
		public LineSignatureMap(int limit = 4096)
		{
			this.limit = limit;
		}

		public int Count => drawn.Count;

		/// <summary>True when more lines were drawn than are remembered: which of them changed is not known.</summary>
		public bool Overflowed { get; private set; }

		/// <summary>Notes that <paramref name="line"/> was drawn with <paramref name="signature"/>.</summary>
		public void Record(TLine line, long signature)
		{
			if (Overflowed)
				return;
			if (drawn.Count >= limit && !drawn.ContainsKey(line)) {
				Overflowed = true;
				drawn.Clear();
				return;
			}
			drawn[line] = signature;
		}

		/// <summary>
		/// The remembered lines whose signature is no longer what was drawn. <paramref name="current"/> gives a line's
		/// signature now, or null for a line that is not shown any more. Changed and vanished lines are forgotten: a
		/// line is remembered again when it is drawn again. Also ends an overflow.
		/// </summary>
		public List<TLine> TakeChanged(Func<TLine, long?> current)
		{
			var changed = new List<TLine>();
			List<TLine> forgotten = null;
			foreach (var pair in drawn) {
				long? now = current(pair.Key);
				if (now == pair.Value)
					continue;
				(forgotten ??= new List<TLine>()).Add(pair.Key);
				if (now != null)
					changed.Add(pair.Key);
			}
			if (forgotten != null)
				foreach (var line in forgotten)
					drawn.Remove(line);
			Overflowed = false;
			return changed;
		}

		public void Clear()
		{
			drawn.Clear();
			Overflowed = false;
		}

		/// <summary>Folds one more value into a signature (FNV-1a over the value's bytes).</summary>
		public static long Add(long signature, long value)
		{
			unchecked {
				ulong hash = (ulong)signature;
				for (int i = 0; i < 8; i++) {
					hash ^= (byte)(value >> (i * 8));
					hash *= 1099511628211UL;
				}
				return (long)hash;
			}
		}

		/// <summary>The signature of a line nothing was drawn for.</summary>
		public const long Empty = unchecked((long)14695981039346656037UL);
	}

	static class DecorationDifference
	{
		/// <summary>
		/// The offsets at which two sets of decorations differ: of every item that is in one and not in the other.
		/// An item is its offset and whatever else decides how it is drawn.
		/// </summary>
		public static List<int> ChangedOffsets<T>(IEnumerable<(int Offset, T Item)> before, IEnumerable<(int Offset, T Item)> after)
		{
			var old = new HashSet<(int, T)>(before);
			var changed = new List<int>();
			foreach (var item in after) {
				if (!old.Remove(item))
					changed.Add(item.Offset);
			}
			foreach (var item in old)
				changed.Add(item.Item1);
			return changed;
		}
	}
}
