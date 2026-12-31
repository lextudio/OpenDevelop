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
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Editor.Search
{
	public sealed class SearchRootNode : SearchNode
	{
		ObservableCollection<SearchResultNode> resultNodes;
		ObservableCollection<SearchFileNode> fileNodes;
		ObservableCollection<SearchProjectNode> projectNodes;
		ObservableCollection<SearchProjectNode> projectAndFileNodes;
		bool wasCancelled;
		
		public string Title { get; private set; }
		
		public bool WasCancelled {
			get {
				return wasCancelled;
			}
			set {
				wasCancelled = value;
				InvalidateText();
			}
		}
		
		public SearchRootNode(string title, IList<SearchResultMatch> results)
		{
			this.Title = title;
			// The user's own code first; OrderBy keeps the order within both parts.
			this.resultNodes = new ObservableCollection<SearchResultNode>(results.OrderBy(r => IsDecompiled(r.FileName)).Select(r => new SearchResultNode(r)));
			this.fileNodes = new ObservableCollection<SearchFileNode>(
				resultNodes.GroupBy(r => r.FileName)
				.Select(g => new SearchFileNode(g.Key, g.ToList()))
			);
			this.projectNodes = new ObservableCollection<SearchProjectNode>(
				resultNodes.GroupBy(r => SearchProjectNode.ProjectOf(r.FileName))
				.Select(g => new SearchProjectNode(g.Key, g.OfType<SearchNode>().ToList()))
			);
			this.projectAndFileNodes = new ObservableCollection<SearchProjectNode>(
				resultNodes.GroupBy(r => SearchProjectNode.ProjectOf(r.FileName))
				.Select(g => new SearchProjectNode(g.Key, g.GroupBy(r => r.FileName).Select(g2 => new SearchFileNode(g2.Key, g2.ToList())).OfType<SearchNode>().ToList()))
			);
			this.IsExpanded = true;
		}

		public void Add(SearchedFile searchedFile)
		{
			var results = searchedFile.Matches.Select(m => new SearchResultNode(m)).ToList();
			if (IsDecompiled(searchedFile.FileName)) {
				resultNodes.AddRange(results);
				fileNodes.Add(new SearchFileNode(searchedFile.FileName, results));
			} else {
				int at = resultNodes.Count;
				while (at > 0 && IsDecompiled(resultNodes[at - 1].FileName))
					at--;
				foreach (var result in results)
					resultNodes.Insert(at++, result);
				InsertBeforeDecompiled(fileNodes, new SearchFileNode(searchedFile.FileName, results), node => IsDecompiled(node.FileName));
			}
			foreach (var g in results.GroupBy(r => SearchProjectNode.ProjectOf(r.FileName))) {
				var p = projectNodes.FirstOrDefault(n => n.Project == g.Key);
				var p2 = projectAndFileNodes.FirstOrDefault(n => n.Project == g.Key);
				if (p == null) {
					InsertBeforeDecompiled(projectNodes, new SearchProjectNode(g.Key, g.OfType<SearchNode>().ToList()), node => node.Project is ReadOnlyProject);
				} else {
					p.Children = new List<SearchNode>(p.Children.Concat(g.AsEnumerable()));
				}
				if (p2 == null) {
					InsertBeforeDecompiled(projectAndFileNodes, new SearchProjectNode(g.Key, g.GroupBy(r => r.FileName).Select(g2 => new SearchFileNode(g2.Key, g2.ToList())).OfType<SearchNode>().ToList()), node => node.Project is ReadOnlyProject);
				} else {
					var f = p2.Children.OfType<SearchFileNode>().FirstOrDefault(n => n.FileName == searchedFile.FileName);
					if (f == null) {
						var list = new List<SearchNode>(p2.Children);
						list.Add(new SearchFileNode(searchedFile.FileName, g.ToList()));
						p2.Children = list;
					} else {
						f.Children = new List<SearchNode>(f.Children.Concat(g.AsEnumerable()));
					}
				}
			}
			InvalidateText();
		}
		
		static bool IsDecompiled(FileName fileName) => DecompiledDocument.Find(fileName) != null;

		/// <summary>At the end of the user's own code, or of everything when the node itself is decompiled.</summary>
		static void InsertBeforeDecompiled<T>(ObservableCollection<T> nodes, T node, Func<T, bool> isDecompiled)
		{
			int at = nodes.Count;
			while (at > 0 && !isDecompiled(node) && isDecompiled(nodes[at - 1]))
				at--;
			nodes.Insert(at, node);
		}

		public void GroupResultsBy(SearchResultGroupingKind kind)
		{
			bool perFile = false;
			switch (kind) {
				case SearchResultGroupingKind.Flat:
					this.Children = resultNodes;
					perFile = false;
					break;
				case SearchResultGroupingKind.PerFile:
					this.Children = fileNodes;
					perFile = true;
					break;
				case SearchResultGroupingKind.PerProject:
					this.Children = projectNodes;
					perFile = false;
					break;
				case SearchResultGroupingKind.PerProjectAndFile:
					this.Children = projectAndFileNodes;
					perFile = true;
					break;
				default:
					throw new ArgumentOutOfRangeException();
			}
			
			foreach (SearchResultNode node in resultNodes) {
				node.ShowFileName = !perFile;
			}
		}
		
		public int Occurrences {
			get { return resultNodes.Count; }
		}
		
		/// <summary>The matches this root holds, in arrival order. Used by the DevFlow
		/// <c>od.search.last-results</c> action for streamed (<see cref="ObserverSearchResult"/>)
		/// searches, whose results are only in these nodes.</summary>
		internal IReadOnlyList<SearchResultNode> ResultNodes {
			get { return resultNodes; }
		}

		protected override object CreateText()
		{
			// AutomationId so DevFlow-based UI-tree tests can prove this node is actually rendered
			// (the TextBlock's Inlines carry the text, which TextBlock.Text doesn't expose).
			TextBlock textBlock = new TextBlock {
				Inlines = {
					new Bold(new Run(this.Title)),
					new Run(" (" + GetOccurrencesString(resultNodes.Count)
					        + StringParser.Parse(" ${res:MainWindow.Windows.SearchResultPanel.In} ")
					        + GetFileCountString(fileNodes.Count) + GetWasCancelledString(WasCancelled) + ")")
				}
			};
			AutomationProperties.SetAutomationId(textBlock, "SearchRootNode");
			return textBlock;
		}
		
		public static string GetOccurrencesString(int count)
		{
			if (count == 1) {
				return StringParser.Parse("${res:MainWindow.Windows.SearchResultPanel.OneOccurrence}");
			} else {
				return StringParser.Parse("${res:MainWindow.Windows.SearchResultPanel.OccurrencesCount}",
				                          new StringTagPair("Count", count.ToString()));
			}
		}
		
		public static string GetFileCountString(int count)
		{
			if (count == 1) {
				return StringParser.Parse("${res:MainWindow.Windows.SearchResultPanel.OneFile}");
			} else {
				return StringParser.Parse("${res:MainWindow.Windows.SearchResultPanel.FileCount}",
				                          new StringTagPair("Count", count.ToString()));
			}
		}
		
		public static string GetWasCancelledString(bool wasCancelled)
		{
			if (wasCancelled)
				return "; " + StringParser.Parse("${res:MainWindow.Windows.SearchResultPanel.Canceled}");
			
			return "";
		}
	}
}
