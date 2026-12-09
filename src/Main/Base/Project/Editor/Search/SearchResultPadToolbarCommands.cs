// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Search
{
	/// <summary>The earlier searches, in the menu that shows one again.</summary>
	[Contribution]
	public sealed class LastSearchResultsAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Last searches") {
			Placements = [ShellPlacements.SearchResultPadToolbarShowLast.WithInsertPosition(insertBefore: "Separator")],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> SearchResultsHost.Current.LastSearches.Select(search => new DynamicMenuCommand(search.Text.Replace("&", "&&"),
				(_, _) => SD.MainThread.InvokeAsync(() => SearchResultsHost.Current.ShowSearchResults(search)))).ToArray();
	}
	
	[Contribution]
	public class ClearSearchResultsList : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.SearchResultPanel.ClearHistory}") {
			Placements = [ShellPlacements.SearchResultPadToolbarShowLast.WithInsertPosition(insertAfter: "Separator").WithPriority(30)],
			ItemId = "ClearRecentList",
		};

		protected override void Run(IClientContext context)
		{
			SearchResultsHost.Current.ClearLastSearchesList();
		}
	}
}
