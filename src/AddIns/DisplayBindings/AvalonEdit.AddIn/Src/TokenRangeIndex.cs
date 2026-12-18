using System;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Finds the tokens that can overlap a text range without looking at every token of the document. The tokens
	/// must be ordered by start offset; they may overlap and nest, which is why the end offsets cannot be searched
	/// directly: the running maximum of the end offsets is searched instead.
	/// </summary>
	sealed class TokenRangeIndex
	{
		public static readonly TokenRangeIndex Empty = new TokenRangeIndex(Array.Empty<int>());

		// maxEnds[i] is the largest end offset among tokens 0..i, so it never decreases.
		readonly int[] maxEnds;

		TokenRangeIndex(int[] maxEnds)
		{
			this.maxEnds = maxEnds;
		}

		/// <summary>True when each start offset is at or after the one before it.</summary>
		public static bool IsOrdered(ReadOnlySpan<int> starts)
		{
			for (int i = 1; i < starts.Length; i++) {
				if (starts[i] < starts[i - 1])
					return false;
			}
			return true;
		}

		/// <summary>Builds the index from the end offset (exclusive) of each token, in start-offset order.</summary>
		public static TokenRangeIndex Create(ReadOnlySpan<int> ends)
		{
			if (ends.Length == 0)
				return Empty;
			var maxEnds = new int[ends.Length];
			int max = int.MinValue;
			for (int i = 0; i < ends.Length; i++) {
				if (ends[i] > max)
					max = ends[i];
				maxEnds[i] = max;
			}
			return new TokenRangeIndex(maxEnds);
		}

		/// <summary>
		/// The index of the first token that ends after <paramref name="rangeStart"/>, or the token count when there
		/// is none. No earlier token overlaps a range starting there. From this index on, the caller walks forward
		/// until a token starts at or after the end of its range.
		/// </summary>
		public int FirstEndingAfter(int rangeStart)
		{
			int low = 0, high = maxEnds.Length;
			while (low < high) {
				int middle = low + (high - low) / 2;
				if (maxEnds[middle] > rangeStart)
					high = middle;
				else
					low = middle + 1;
			}
			return low;
		}
	}
}
