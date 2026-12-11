#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ICSharpCode.SharpDevelop.Editor.Search;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	/// <summary>The Search Results pad's view, which the IDE owns: what Find References and Find in Files last showed.</summary>
	[DevFlowUIThread]
	public static class SearchResultsDevFlowActions
	{
		[DevFlowAction("od.search.last-results", Description = "What the Search Results pad last showed: title, the pad's own text (with the occurrence count) and every match's file/line/column. count is -1 when no search was shown or the last result is not a DefaultSearchResult (the Find References and plain-text search flows both produce one). Lets a test verify what a real command, such as the editor's Find References context-menu item, put into the pad.")]
		public static string LastResults()
		{
			var last = SearchResultsHost.Current?.LastSearches.LastOrDefault();
			if (last is not DefaultSearchResult result)
				return JsonSerializer.Serialize(new { count = -1, found = last != null });
			// A streamed search (ObserverSearchResult) keeps its matches in the pad's result nodes;
			// DefaultSearchResult.Matches is empty for it. Reading Matches alone reported zero for
			// everything the Find in Files dialog's Find All now streams into the pad.
			IReadOnlyList<SearchResultMatch> matches = result is ObserverSearchResult observer
				? observer.StreamedMatches
				: result.Matches;
			return JsonSerializer.Serialize(new {
				found = true,
				text = result.Text,
				count = matches.Count,
				matches = matches.Select(m => new {
					filePath = m.FileName?.ToString(),
					line = m.StartLocation.Line,
					column = m.StartLocation.Column
				})
			});
		}
	}
}
