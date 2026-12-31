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

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Legacy payload formerly published directly by <c>AvalonDockLayout</c>. The workbench now
	/// owns publication and uses <see cref="WorkbenchContextChangedEventArgs"/> so one snapshot
	/// includes the dock, document and view state together.
	/// </summary>
	public sealed class ActiveDockContentChangedEventArgs : EventArgs
	{
		public object Content { get; }

		public ActiveDockContentChangedEventArgs(object content)
		{
			Content = content;
		}
	}

	/// <summary>
	/// The IWorkbenchLayout object is responsible for the layout of
	/// the workspace, it shows the contents, chooses the IWorkbenchWindow
	/// implementation etc. it could be attached/detached at the runtime
	/// to a workbench.
	/// </summary>
	interface IWorkbenchLayout
	{
		/// <summary>
		/// The active workbench window.
		/// </summary>
		IWorkbenchWindow ActiveWorkbenchWindow {
			get;
		}
		
		/// <summary>
		/// Gets the open workbench windows.
		/// </summary>
		IList<IWorkbenchWindow> WorkbenchWindows {
			get;
		}
		
		/// <summary>
		/// The active content. This can be either a IViewContent or a IPadContent, depending on
		/// where the focus currently is.
		/// </summary>
		IServiceProvider ActiveContent {
			get;
		}

		/// <summary>
		/// The docking layer's own raw active content - a tool pane's bound model (e.g. the Projects
		/// pad's ToolPaneModel) or a document window, whichever the user last focused. Unlike
		/// <see cref="ActiveContent"/> (deliberately document-gated, see its doc comment), this
		/// reflects a focused tool pane too.
		///
		/// Cross-module consumers should use <see cref="IWorkbench.ActiveDockContent"/> and the
		/// <see cref="WorkbenchContextChangedEventArgs"/> message instead of depending on this
		/// layout-level implementation detail.
		/// </summary>
		object ActiveDockContent {
			get;
		}

		event EventHandler ActiveWorkbenchWindowChanged;
		event EventHandler ActiveContentChanged;
		
		/// <summary>
		/// Attaches this layout manager to a workbench object.
		/// </summary>
		void Attach(IWorkbench workbench);
		
		/// <summary>
		/// Detaches this layout manager from the current workspace.
		/// </summary>
		void Detach();
		
		/// <summary>
		/// Shows a new <see cref="IPadContent"/>.
		/// </summary>
		void ShowPad(PadDescriptor padDescriptor);
		
		/// <summary>
		/// Activates a pad (Show only makes it visible but Activate does
		/// bring it to foreground)
		/// </summary>
		void ActivatePad(PadDescriptor padDescriptor);

		/// <summary>Shows a pad in front of those that share its place, and leaves the keyboard where it is.</summary>
		void BringPadForward(PadDescriptor padDescriptor);
		
		/// <summary>
		/// Hides a <see cref="IPadContent"/>.
		/// </summary>
		void HidePad(PadDescriptor padDescriptor);
		
		/// <summary>
		/// Closes and disposes a <see cref="IPadContent"/>.
		/// </summary>
		void UnloadPad(PadDescriptor padDescriptor);
		
		/// <summary>
		/// Returns true, if the pad header is visible (the pad content doesn't need to be visible).
		/// </summary>
		bool IsVisible(PadDescriptor padDescriptor);
		
		/// <summary>
		/// Shows a new <see cref="IViewContent"/> and optionally switches to it.
		/// </summary>
		IWorkbenchWindow ShowView(IViewContent content, bool switchToOpenedView);
		
		void LoadConfiguration();

		/// <summary>
		/// Loads the arrangement of the layout that was switched to. The Walkthroughs pad stays in front if it is there now: its
		/// next step often starts the debugger, and so another layout.
		/// </summary>
		/// <param name="keepOpenPads">Hides no pad that is open now, for a layout the IDE switches to by itself.</param>
		void LoadSwitchedConfiguration(bool keepOpenPads);
		void StoreConfiguration();
		
		/// <summary>Writes the arrangement of now into a file.</summary>
		void SaveLayout(string fileName);

		/// <summary>
		/// Arranges the pads exactly as the file says; one it does not name is hidden. Documents stay open. It becomes the
		/// arrangement of the current layout.
		/// </summary>
		/// <param name="keepWalkthroughs">Leaves the Walkthroughs pad open while the user reads it.</param>
		void ApplyLayout(string fileName, bool keepWalkthroughs);

		/// <summary>Gives the current layout the arrangement it had before the first <see cref="ApplyLayout"/>; without one nothing changes.</summary>
		void BringBackReplacedLayout();

		/// <summary>Gives the current layout the arrangement the IDE ships, with only the pads that are open in a new installation.</summary>
		void ResetLayout();

		void SwitchLayout(string layoutName);
	}
}
