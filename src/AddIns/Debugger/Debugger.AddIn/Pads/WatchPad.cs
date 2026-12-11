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
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Debugger.AddIn.Pads.Controls;
using ICSharpCode.ILSpy.Controls.TreeView;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.ILSpyX.TreeView.PlatformAbstractions;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The expressions the user watches.</summary>
	[Contribution]
	public sealed class WatchPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Watch}", "PadIcons.Watches");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => WatchPadViewModel.Instance.Control, cancellationToken);
	}

	class WatchRootNode : SharpTreeNode
	{
		// SharpTreeView duplicate resolution (2026-08-02): ILSpyX's SharpTreeNode folds
		// GetDropEffect/CanPaste/Paste into a single CanDrop/Drop pair (see
		// doc/technotes/ilspy.md "SharpTreeView duplicate resolution"), so what used to be a
		// paste-via-clipboard-format check plus a separate drop-effect getter is now one
		// CanDrop/Drop pair operating on the drag event's own IPlatformDataObject.
		public override bool CanDrop(IPlatformDragEventArgs e, int index)
		{
			return e.Data.GetDataPresent(DataFormats.StringFormat);
		}

		public override void Drop(IPlatformDragEventArgs e, int index)
		{
			var watchValue = e.Data.GetData(DataFormats.StringFormat) as string;
			if (string.IsNullOrEmpty(watchValue)) return;

			WatchPadViewModel.Instance.AddWatch(watchValue);
		}
	}

	static class WpfExtensions
	{
		public static T FindAncestor<T>(this DependencyObject d) where T : class
		{
			return AncestorsAndSelf(d).OfType<T>().FirstOrDefault();
		}

		public static IEnumerable<DependencyObject> AncestorsAndSelf(this DependencyObject d)
		{
			while (d != null) {
				yield return d;
				d = VisualTreeHelper.GetParent(d);
			}
		}

	}
}
