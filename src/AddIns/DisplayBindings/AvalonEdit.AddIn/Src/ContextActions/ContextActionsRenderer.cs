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
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Refactoring;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn.ContextActions
{
	/// <summary>
	/// Shows the light bulb popup with context actions, floating over the editor's left margin on the caret line.
	/// </summary>
	public sealed class ContextActionsRenderer : IDisposable
	{
		readonly CodeEditorView editorView;
		ObservableCollection<IContextActionProvider> providers = new ObservableCollection<IContextActionProvider>();
		
		ITextEditor Editor { get { return this.editorView.Adapter; } }
		
		/// <summary>
		/// This popup is reused (closed and opened again).
		/// </summary>
		ContextActionsBulbPopup popup;
		
		/// <summary>
		/// Delays the available actions resolution so that it does not get called too often when user holds an arrow.
		/// </summary>
		DispatcherTimer delayMoveTimer;
		readonly IDisposable workbenchContextSubscription;
		const int delayMoveMilliseconds = 500;
		
		public ContextActionsRenderer(CodeEditorView editor)
		{
			if (editor == null)
				throw new ArgumentNullException("editor");
			this.editorView = editor;
			
			this.editorView.TextArea.Caret.PositionChanged += CaretPositionChanged;
			
			this.editorView.KeyDown += new KeyEventHandler(ContextActionsRenderer_KeyDown);
			providers.CollectionChanged += providers_CollectionChanged;
			
			editor.TextArea.TextView.ScrollOffsetChanged += ScrollChanged;
			// The bulb is a popup at a place on the screen: it does not follow the editor when the window or a pane is resized.
			editor.TextArea.TextView.SizeChanged += ScrollChanged;
			// And the place is not final when it opens before the layout of a docked or floated document is settled.
			editor.TextArea.TextView.LayoutUpdated += delegate { popup?.FollowCaretLine(this.editorView.TextArea.Caret.Line); };
			this.delayMoveTimer = new DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(delayMoveMilliseconds) };
			this.delayMoveTimer.Stop();
			this.delayMoveTimer.Tick += TimerMoveTick;
			workbenchContextSubscription = MessageBus<WorkbenchContextChangedEventArgs>.Subscribe(WorkbenchSingleton_Workbench_ActiveViewContentChanged);
		}
		
		public void Dispose()
		{
			workbenchContextSubscription.Dispose();
			ClosePopup();
		}
		
		public IList<IContextActionProvider> Providers {
			get { return providers; }
		}
		
		void providers_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
		{
			StartTimer();
		}
		
		async void ContextActionsRenderer_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control) {
				if (popup == null)
					popup = new ContextActionsBulbPopup(editorView.TextArea);
				if (popup.IsOpen && popup.ViewModel != null && popup.ViewModel.Actions != null && popup.ViewModel.Actions.Count > 0) {
					popup.IsDropdownOpen = true;
					popup.Focus();
				} else {
					ClosePopup();
					// Popup is not shown but user explicitely requests it
					var popupVM = BuildPopupViewModel();
					this.cancellationTokenSourceForPopupBeingOpened = new CancellationTokenSource();
					var cancellationToken = cancellationTokenSourceForPopupBeingOpened.Token;
					try {
						await popupVM.LoadActionsAsync(cancellationToken);
						if (popupVM.Actions.Count == 0)
							await popupVM.LoadHiddenActionsAsync(cancellationToken);
					} catch (OperationCanceledException) {
						return;
					}
					if (cancellationToken.IsCancellationRequested)
						return;
					this.cancellationTokenSourceForPopupBeingOpened = null;
					if (popupVM.Actions.Count == 0 && popupVM.HiddenActions.Count == 0)
						return;
					this.popup.ViewModel = popupVM;
					this.popup.IsDropdownOpen = true;
					this.popup.IsHiddenActionsExpanded = popupVM.Actions.Count == 0;
					this.popup.OpenAtCaretLine(this.Editor);
					this.popup.Focus();
				}
			}
		}

		void ScrollChanged(object sender, EventArgs e)
		{
			StartTimer();
		}

		/// <summary>The window of the editor moved: the bulb closes, and opens again at the new place.</summary>
		internal void WindowMoved() => StartTimer();
		
		CancellationTokenSource cancellationTokenSourceForPopupBeingOpened;
		
		async void TimerMoveTick(object sender, EventArgs e)
		{
			if (!delayMoveTimer.IsEnabled)
				return;
			ClosePopup();
			
			// Don't show the context action popup when the caret is outside the editor boundaries
			var textView = this.editorView.TextArea.TextView;
			Rect editorRect = new Rect((Point)textView.ScrollOffset, textView.RenderSize);
			Rect caretRect = this.editorView.TextArea.Caret.CalculateCaretRectangle();
			if (!editorRect.Contains(caretRect))
				return;
			
			// Don't show the context action popup when the text editor is invisible, i.e., the Forms Designer is active.
			if (PresentationSource.FromVisual(textView) == null) return;
			
			ContextActionsBulbViewModel popupVM = BuildPopupViewModel();
			this.cancellationTokenSourceForPopupBeingOpened = new CancellationTokenSource();
			var cancellationToken = cancellationTokenSourceForPopupBeingOpened.Token;
			try {
				await popupVM.LoadActionsAsync(cancellationToken);
			} catch (OperationCanceledException) {
				AddInLog.Log.Debug("Cancelled loading context actions.");
				return;
			}
			if (cancellationToken.IsCancellationRequested)
				return;
			this.cancellationTokenSourceForPopupBeingOpened = null;
			if (popupVM.Actions.Count == 0)
				return;
			// An async void handler: an exception thrown while building or opening the popup (for instance
			// a platform that cannot host it) would otherwise escape to the dispatcher as an unhandled error.
			try {
				if (popup == null)
					popup = new ContextActionsBulbPopup(editorView.TextArea);
				this.popup.ViewModel = popupVM;
				this.popup.OpenAtCaretLine(this.Editor);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Could not open the context actions popup: " + ex.Message);
			}
		}
		
		ContextActionsBulbViewModel BuildPopupViewModel()
		{
			var actionsProvider = new EditorActionsProvider(new EditorRefactoringContext(this.Editor), providers.ToArray());
			return new ContextActionsBulbViewModel(actionsProvider);
		}

		void CaretPositionChanged(object sender, EventArgs e)
		{
			StartTimer();
		}
		
		void StartTimer()
		{
			ClosePopup();
			// Not by itself in a large file: the providers read the whole text after every caret move. The shortcut still opens it.
			if (providers.Count == 0 || LargeFileMode.IsOn(this.editorView.Document))
				return;
			IViewContent activeViewContent = SD.Workbench.ActiveViewContent;
			if (activeViewContent != null && activeViewContent.PrimaryFileName == this.Editor.FileName)
				delayMoveTimer.Start();
		}
		
		void ClosePopup()
		{
			if (cancellationTokenSourceForPopupBeingOpened != null) {
				AddInLog.Log.Debug("Loading context actions - requesting cancellation.");
				cancellationTokenSourceForPopupBeingOpened.Cancel();
				cancellationTokenSourceForPopupBeingOpened = null;
			}
			
			this.delayMoveTimer.Stop();
			if (popup != null) {
				this.popup.Close();
				this.popup.IsDropdownOpen = false;
				this.popup.IsHiddenActionsExpanded = false;
				this.popup.ViewModel = null;
			}
		}
		void WorkbenchSingleton_Workbench_ActiveViewContentChanged(object sender, EventArgs e)
		{
			// open the popup again if in current file
			StartTimer();
		}
	}
}
