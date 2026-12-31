using System;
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

		/// <summary>The first result of <paramref name="find"/> in the files after <paramref name="start"/> (-1: from the first one on), that one last. A file
		/// that has none, or cannot be read, is looked at once.</summary>
		public static T FirstInFiles<T>(int start, int count, Func<int, T> find) where T : class
		{
			for (int i = 1; i <= count; i++) {
				if (find((start + i) % count) is { } result)
					return result;
			}
			return null;
		}

		/// <summary>Whether the search went past the last file, or the end of the only one, before it found the match in the file at
		/// <paramref name="matchFile"/>. It began in the file at <paramref name="startFile"/>, -1 for none of them, whose rest it has searched first.</summary>
		/// <param name="scope">The selection to search in, or null. While all of it is still selected, the search has only begun.</param>
		public static bool ContinuedFromBeginning(int startFile, int matchFile, ISegment scope, int selectionStart, int selectionLength)
			=> startFile >= 0 && matchFile <= startFile
				&& (scope == null || selectionStart > scope.Offset || selectionStart + selectionLength < scope.EndOffset);
	}
}