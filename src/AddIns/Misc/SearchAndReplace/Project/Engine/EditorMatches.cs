using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Search;

namespace SearchAndReplace
{
	/// <summary>The match at the selection of an editor and the one that comes after it.</summary>
	public static class EditorMatches
	{
		/// <summary>The match that is exactly the selected text, whoever selected it. Null when the selection is something else.</summary>
		public static ISearchResult Selected(ISearchStrategy strategy, ITextSource document, int selectionStart, int selectionLength)
		{
			var match = strategy.FindNext(document, selectionStart, selectionLength);
			return match != null && match.Offset == selectionStart && match.Length == selectionLength ? match : null;
		}

		/// <summary>The first match from <paramref name="start"/> on, the end of the selection or the caret. An empty match there, as of "^",
		/// is where the search stands already.</summary>
		public static ISearchResult Next(ISearchStrategy strategy, ITextSource document, int start, int end)
		{
			for (int from = start; from < end; from++) {
				var match = strategy.FindNext(document, from, end - from);
				if (match == null || match.Length > 0 || match.Offset > start)
					return match;
			}
			return null;
		}
	}
}