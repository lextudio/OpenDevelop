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
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Widgets;

namespace ICSharpCode.AvalonEdit.AddIn.ContextActions
{
	/// <summary>
	/// The popup for context actions.
	/// </summary>
	public class ContextActionsBulbPopup : ExtendedPopup
	{
		/// <summary>
		/// The size of the closed bulb's 18x18 image.
		/// It is as wide as the icon bar, so the bulb covers exactly one icon bar cell.
		/// </summary>
		public const double BulbSize = 18;

		readonly UIElement parent;

		public ContextActionsBulbPopup(UIElement parent) : base(parent)
		{
			this.parent = parent;
			this.UseLayoutRounding = true;
			TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
			
			this.StaysOpen = true;
			this.AllowsTransparency = true;
			this.ChildControl = new ContextActionsBulbControl();
			// Close when any action excecuted
			this.ChildControl.ActionExecuted += delegate { CloseAndReturnToEditor(); };
		}
		
		protected override void OnKeyDown(KeyEventArgs e)
		{
			base.OnKeyDown(e);
			if (e.Key == Key.Escape)
				CloseAndReturnToEditor();
		}

		/// <summary>The list has taken the keyboard, which goes nowhere when it closes: Ctrl+Z after an action would do nothing.</summary>
		void CloseAndReturnToEditor()
		{
			Close();
			parent.Focus();
		}
		
		public void Close()
		{
			this.IsOpenIfFocused = false;
		}
		
		private ContextActionsBulbControl ChildControl
		{
			get { return (ContextActionsBulbControl)this.Child; }
			set { this.Child = value; }
		}
		
		public ContextActionsBulbViewModel ViewModel
		{
			get { return (ContextActionsBulbViewModel)this.DataContext; }
			set { this.DataContext = value; }
		}
		
		public bool IsDropdownOpen { get { return ChildControl.IsOpen; } set {ChildControl.IsOpen = value; } }
		
		public bool IsHiddenActionsExpanded { get { return ChildControl.IsHiddenActionsExpanded; } set {ChildControl.IsHiddenActionsExpanded = value; } }
		
		public new void Focus()
		{
			if (this.ViewModel.Actions.Count > 0) {
				this.ChildControl.ActionsTreeView.Focus();
			} else {
				this.ChildControl.HiddenActionsTreeView.Focus();
			}
		}
		
		/// <summary>
		/// Opens the bulb on the caret line, floating over the editor's left margin.
		/// </summary>
		public void OpenAtCaretLine(ITextEditor editor)
		{
			Point position;
			if (TryGetBulbScreenPosition(editor.Caret.Line, out position)) {
				this.HorizontalOffset = position.X;
				this.VerticalOffset = position.Y;
				this.Placement = PlacementMode.Absolute;
			} else {
				// No rendered line to anchor to: above the start of the caret line.
				ContextActionsPopup.SetPosition(this, editor, editor.Caret.Line, 1);
				this.VerticalOffset -= 16;
			}
			this.IsOpenIfFocused = true;
		}

		/// <summary>Moves the open bulb when the layout moved the line it belongs to.</summary>
		internal void FollowCaretLine(int line)
		{
			if (!IsOpenIfFocused || !TryGetBulbScreenPosition(line, out Point position))
				return;
			// A screen position comes from whole pixels.
			if (Math.Abs(position.X - HorizontalOffset) < 1 && Math.Abs(position.Y - VerticalOffset) < 1 && Placement == PlacementMode.Absolute)
				return;
			HorizontalOffset = position.X;
			VerticalOffset = position.Y;
			Placement = PlacementMode.Absolute;
		}

		/// <summary>
		/// Where the bulb goes for a document line, in screen device-independent units: vertically centred
		/// on the text line that has the caret, and horizontally at the start of the line-number column, so the
		/// icon bar stays free for breakpoints and bookmarks. Without line numbers the bulb is centred on the
		/// icon bar; an editor with neither has it directly left of the text.
		/// </summary>
		internal bool TryGetBulbScreenPosition(int line, out Point screenPosition)
		{
			screenPosition = default(Point);
			var textArea = parent as TextArea;
			var textView = textArea == null ? null : textArea.TextView;
			if (textView == null || textView.Document == null || line < 1 || line > textView.Document.LineCount
			    || PresentationSource.FromVisual(textView) == null)
				return false;
			textView.EnsureVisualLines();
			VisualLine visualLine = textView.GetVisualLine(line);
			if (visualLine == null)
				return false;
			// On a wrapped line the caret can be on a later text line than the first.
			var textLine = textArea.Caret.Line == line
				? visualLine.GetTextLine(textArea.Caret.VisualColumn)
				: visualLine.TextLines[0];
			double top = visualLine.GetTextLineVisualYPosition(textLine, VisualYPosition.TextMiddle)
				- textView.VerticalOffset - BulbSize / 2;

			var lineNumbers = textArea.LeftMargins.OfType<LineNumberMargin>().FirstOrDefault(m => m.IsVisible && m.ActualWidth > 0);
			var iconBar = textArea.LeftMargins.OfType<IconBarMargin>().FirstOrDefault();
			Visual anchor;
			double left;
			if (lineNumbers != null) {
				anchor = lineNumbers;
				left = 0;
			} else if (iconBar != null && iconBar.ActualWidth > 0) {
				anchor = iconBar;
				left = (iconBar.ActualWidth - BulbSize) / 2;
			} else {
				anchor = textView;
				left = -BulbSize;
				// Without any margin left of the text there is no room for the bulb beside it.
				if (textView.TranslatePoint(new Point(left, 0), textArea).X < 0)
					return false;
			}
			screenPosition = anchor.PointToScreenInDeviceIndependentUnits(new Point(left, top));
			return true;
		}
	}
}
