// Copyright (c) 2026 LeXtudio Inc.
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
using System.Windows.Controls;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>
	/// The user's options for the document tab strip. The Options dialog writes them and the workbench
	/// layout applies them, also while the IDE runs (it listens for properties with <see cref="PropertyPrefix"/>).
	/// </summary>
	public static class DocumentTabOptions
	{
		/// <summary>The prefix every property of this class is stored under.</summary>
		public const string PropertyPrefix = "ICSharpCode.SharpDevelop.Gui.DocumentTabs.";

		const string PlacementProperty = PropertyPrefix + "Placement";
		const string PinnedTabsInSeparateRowProperty = PropertyPrefix + "PinnedTabsInSeparateRow";
		const string ShowPinButtonOnUnpinnedTabsProperty = PropertyPrefix + "ShowPinButtonOnUnpinnedTabs";
		const string WrapTabsProperty = PropertyPrefix + "WrapTabs";
		const string PreviewSelectedFilesProperty = PropertyPrefix + "PreviewSelectedFiles";
		const string PreviewNavigatedFilesProperty = PropertyPrefix + "PreviewNavigatedFiles";

		/// <summary>
		/// Where the tabs are: <see cref="Dock.Top"/> (a strip above the documents), or <see cref="Dock.Left"/>
		/// or <see cref="Dock.Right"/> (a list beside them). Any other stored value reads as Top.
		/// </summary>
		public static Dock Placement {
			get {
				string stored = PropertyService.Get(PlacementProperty, nameof(Dock.Top));
				return Enum.TryParse(stored, out Dock placement) && (placement == Dock.Left || placement == Dock.Right)
					? placement
					: Dock.Top;
			}
			set { PropertyService.Set(PlacementProperty, value.ToString()); }
		}

		/// <summary>Whether the pinned tabs get a row of their own above the other tabs.</summary>
		public static bool PinnedTabsInSeparateRow {
			get { return PropertyService.Get(PinnedTabsInSeparateRowProperty, false); }
			set { PropertyService.Set(PinnedTabsInSeparateRowProperty, value); }
		}

		/// <summary>Whether an unpinned tab offers a pin button while it is selected or under the pointer.</summary>
		public static bool ShowPinButtonOnUnpinnedTabs {
			get { return PropertyService.Get(ShowPinButtonOnUnpinnedTabsProperty, true); }
			set { PropertyService.Set(ShowPinButtonOnUnpinnedTabsProperty, value); }
		}

		/// <summary>Whether tabs that do not fit in one row continue on further rows instead of being hidden.</summary>
		public static bool WrapTabs {
			get { return PropertyService.Get(WrapTabsProperty, false); }
			set { PropertyService.Set(WrapTabsProperty, value); }
		}

		/// <summary>Whether a single click on a file in the Projects pad opens it in the preview tab.</summary>
		public static bool PreviewSelectedFiles {
			get { return PropertyService.Get(PreviewSelectedFilesProperty, true); }
			set { PropertyService.Set(PreviewSelectedFilesProperty, value); }
		}

		/// <summary>
		/// Whether a file that navigation opens (Go To Definition, a search result, the debugger showing the
		/// current statement) goes to the preview tab instead of getting a tab of its own.
		/// </summary>
		public static bool PreviewNavigatedFiles {
			get { return PropertyService.Get(PreviewNavigatedFilesProperty, true); }
			set { PropertyService.Set(PreviewNavigatedFilesProperty, value); }
		}
	}
}
