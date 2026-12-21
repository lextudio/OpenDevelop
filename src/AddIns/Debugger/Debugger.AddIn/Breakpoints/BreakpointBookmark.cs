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
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Editor;

namespace Debugger.AddIn.Breakpoints
{
	public class BreakpointBookmark : SDMarkerBookmark, IBreakpointBookmark, IInlineGlyphBookmark
	{
		bool isHealthy = true;
		bool isEnabled = true;
		string condition;
		string hitCondition;
		string logMessage;
		bool takesSnapshot;

		public event EventHandler<EventArgs> ConditionChanged;
		public event EventHandler<EventArgs> HitConditionChanged;
		public event EventHandler<EventArgs> LogMessageChanged;

		/// <summary>A DAP logpoint message: when set, the breakpoint logs the message (with {expr}
		/// interpolation) and continues instead of stopping (a "tracepoint").</summary>
		public string LogMessage {
			get { return logMessage; }
			set {
				if (logMessage != value) {
					logMessage = value;
					if (LogMessageChanged != null)
						LogMessageChanged(this, EventArgs.Empty);
					Redraw();
				}
			}
		}

		/// <summary>Records the call stack and the variables when hit, for the Snapshots window, and continues instead of stopping.</summary>
		[DefaultValue(false)]
		public bool TakesSnapshot {
			get { return takesSnapshot; }
			set {
				if (takesSnapshot != value) {
					takesSnapshot = value;
					Redraw();
				}
			}
		}

		bool isTemporary;
		string filter;
		string waitFor;
		string labels;
		int snapshotLimit;
		string snapshotExpressions;

		/// <summary>Removed once it stops the program.</summary>
		[DefaultValue(false)]
		public bool IsTemporary {
			get { return isTemporary; }
			set { Set(ref isTemporary, value); }
		}

		/// <summary>The threads and processes it is for, in Visual Studio's syntax: <c>ThreadName = "Worker" &amp; ProcessId = 12</c>.</summary>
		[DefaultValue(null)]
		public string Filter {
			get { return filter; }
			set { Set(ref filter, string.IsNullOrWhiteSpace(value) ? null : value.Trim()); }
		}

		/// <summary>The <see cref="Key"/> of the breakpoint that has to be hit, in the same session, before this one is active.</summary>
		[DefaultValue(null)]
		public string WaitFor {
			get { return waitFor; }
			set { Set(ref waitFor, string.IsNullOrEmpty(value) ? null : value); }
		}

		/// <summary>The breakpoint's labels, separated by commas, which the Breakpoints window searches.</summary>
		[DefaultValue(null)]
		public string Labels {
			get { return labels; }
			set { Set(ref labels, string.IsNullOrWhiteSpace(value) ? null : string.Join(", ", SplitLabels(value))); }
		}

		/// <summary>How many snapshots a snapshot point takes in a session; 0 for no limit.</summary>
		[DefaultValue(0)]
		public int SnapshotLimit {
			get { return snapshotLimit; }
			set { Set(ref snapshotLimit, Math.Max(0, value)); }
		}

		/// <summary>Expressions a snapshot point also records, separated by semicolons.</summary>
		[DefaultValue(null)]
		public string SnapshotExpressions {
			get { return snapshotExpressions; }
			set { Set(ref snapshotExpressions, string.IsNullOrWhiteSpace(value) ? null : value.Trim()); }
		}

		string key;

		/// <summary>The breakpoint's name for the breakpoints that wait for it, kept with it; made when first needed.</summary>
		[DefaultValue(null)]
		public string Key {
			get { return key; }
			set { key = value; }
		}

		internal string EnsureKey() => key ??= Guid.NewGuid().ToString("N").Substring(0, 12);

		internal static IEnumerable<string> SplitLabels(string text)
			=> (text ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

		internal IReadOnlyList<string> SnapshotExpressionList
			=> (snapshotExpressions ?? string.Empty).Split(';').Select(e => e.Trim()).Where(e => e.Length > 0).ToList();

		/// <summary>The breakpoint this one waits for, if it is still there.</summary>
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public BreakpointBookmark WaitForBreakpoint
			=> waitFor == null ? null : SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().FirstOrDefault(b => b != this && b.key == waitFor);

		void Set<T>(ref T field, T value)
		{
			if (EqualityComparer<T>.Default.Equals(field, value)) return;
			field = value;
			Redraw();
		}

		public string Condition {
			get { return condition; }
			set {
				if (condition != value) {
					condition = value;
					if (ConditionChanged != null)
						ConditionChanged(this, EventArgs.Empty);
					Redraw();
				}
			}
		}

		/// <summary>
		/// A DAP "hitCondition" expression (e.g. "5", "&gt;=5", "%3") - the adapter only stops once
		/// the hit count satisfies this expression. Independent of <see cref="Condition"/>; a
		/// breakpoint may have either, both, or neither set.
		/// </summary>
		public string HitCondition {
			get { return hitCondition; }
			set {
				if (hitCondition != value) {
					hitCondition = value;
					if (HitConditionChanged != null)
						HitConditionChanged(this, EventArgs.Empty);
					Redraw();
				}
			}
		}
		
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public object InternalBreakpointObject { get; set; }

		bool isColumnBreakpoint;
		TextLocation resolvedEnd;
		ITextAnchor resolvedEndAnchor;
		IDocument resolvedEndDocument;

		/// <summary>
		/// Whether the breakpoint is for the statement at its column instead of whatever its line starts with. Such a
		/// breakpoint sends its column to the debug adapter, shares its line with other breakpoints and marks only
		/// its own statement.
		/// </summary>
		[DefaultValue(false)]
		public bool IsColumnBreakpoint {
			get { return isColumnBreakpoint; }
			set {
				if (isColumnBreakpoint != value) {
					isColumnBreakpoint = value;
					SetMarker();
				}
			}
		}

		public override bool IsDistinguishedByColumn {
			get { return isColumnBreakpoint; }
		}

		/// <summary>
		/// Records where the statement the debug adapter bound this breakpoint to ends (1-based, the column after its
		/// last character), which is what a column breakpoint marks. Not saved: the next session reports it again.
		/// </summary>
		public void SetResolvedEnd(int endLine, int endColumn)
		{
			resolvedEnd = endLine > 0 && endColumn > 0 ? new TextLocation(endLine, endColumn) : TextLocation.Empty;
			resolvedEndAnchor = null;
			SetMarker();
		}

		/// <summary>Re-creates the markers of the breakpoints on a line: each one's range depends on its neighbours.</summary>
		public static void RefreshMarkers(FileName fileName, int line)
		{
			if (fileName == null) return;
			foreach (var breakpoint in SD.BookmarkManager.GetBookmarks(fileName).OfType<BreakpointBookmark>().Where(b => b.LineNumber == line).ToList()) {
				breakpoint.SetMarker();
				breakpoint.Redraw();
			}
		}

		/// <summary>The offsets this breakpoint marks: its statement for a column breakpoint, otherwise its line up to the next column breakpoint.</summary>
		void GetMarkedRange(out int start, out int end)
		{
			IDocumentLine line = this.Document.GetLineByNumber(this.LineNumber);
			start = line.Offset;
			end = line.EndOffset;
			if (isColumnBreakpoint) {
				start = Math.Min(line.EndOffset, line.Offset + Math.Max(0, this.ColumnNumber - 1));
				int resolved = GetResolvedEndOffset();
				if (resolved > start) {
					end = resolved;
					return;
				}
			}
			// Up to the next breakpoint of the line, so that neighbours stay distinguishable before the adapter has bound them
			int from = isColumnBreakpoint ? this.ColumnNumber : 0;
			if (this.FileName == null) return;
			int next = SD.BookmarkManager.GetBookmarks(this.FileName).OfType<BreakpointBookmark>()
				.Where(b => b != this && b.isColumnBreakpoint && b.LineNumber == this.LineNumber && b.ColumnNumber > from)
				.Select(b => b.ColumnNumber).DefaultIfEmpty(0).Min();
			if (next > 0) {
				int nextOffset = Math.Min(line.EndOffset, line.Offset + next - 1);
				if (nextOffset > start) end = nextOffset;
			}
		}

		/// <summary>The other breakpoints of this one's line.</summary>
		internal IEnumerable<BreakpointBookmark> Neighbours {
			get {
				if (this.FileName == null) return Enumerable.Empty<BreakpointBookmark>();
				int line = this.LineNumber;
				return SD.BookmarkManager.GetBookmarks(this.FileName).OfType<BreakpointBookmark>().Where(b => b != this && b.LineNumber == line);
			}
		}

		/// <summary>The text this breakpoint marks, shortened: what tells the breakpoints of one line apart in a list.</summary>
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public string StatementText {
			get {
				if (this.Document == null || this.LineNumber < 1 || this.LineNumber > this.Document.LineCount) return string.Empty;
				GetMarkedRange(out int start, out int end);
				string text = this.Document.GetText(start, Math.Max(0, end - start)).Trim();
				int newLine = text.IndexOfAny(new[] { '\r', '\n' });
				if (newLine >= 0) text = text.Substring(0, newLine).TrimEnd() + " \u2026";
				return text.Length > 60 ? text.Substring(0, 60) + "\u2026" : text;
			}
		}

		/// <summary>The location for lists: with the column when the line alone does not identify the breakpoint.</summary>
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public string LocationText {
			get { return isColumnBreakpoint ? this.FileNameAndLineNumber + " : " + this.ColumnNumber : this.FileNameAndLineNumber; }
		}

		/// <summary>What the breakpoint does when hit, in one line; empty for a plain breakpoint.</summary>
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public string BehaviourText {
			get {
				var parts = new List<string>();
				if (!string.IsNullOrEmpty(condition)) parts.Add(condition);
				if (!string.IsNullOrEmpty(hitCondition)) parts.Add("#" + hitCondition);
				if (!string.IsNullOrEmpty(logMessage)) parts.Add("\u00bb " + logMessage);
				if (takesSnapshot) parts.Add(StringParser.Parse("${res:BreakpointEditor.Snapshot}") + (snapshotLimit > 0 ? " \u2264" + snapshotLimit : null));
				if (!string.IsNullOrEmpty(filter)) parts.Add("[" + filter + "]");
				if (WaitForBreakpoint is { } other) parts.Add("\u2190 " + other.LocationText);
				if (isTemporary) parts.Add(StringParser.Parse("${res:BreakpointEditor.Temporary}"));
				return string.Join("   ", parts);
			}
		}

		#region Glyph in the text
		// A breakpoint for a statement shows its icon in front of that statement, and so does the line's own breakpoint
		// once it shares the line: the margin has room for one icon only.
		bool IInlineGlyphBookmark.ShowsInlineGlyph {
			get { return isColumnBreakpoint || Neighbours.Any(); }
		}

		string IInlineGlyphBookmark.InlineGlyphKey {
			get { return (isEnabled ? "e" : "d") + (isHealthy ? "h" : "u") + "|" + BehaviourText; }
		}

		UIElement IInlineGlyphBookmark.CreateInlineGlyph()
		{
			string behaviour = BehaviourText;
			var glyph = new Image {
				Source = this.Image.ImageSource,
				Width = 11, Height = 11,
				Margin = new Thickness(1, 0, 2, 0),
				VerticalAlignment = VerticalAlignment.Center,
				Cursor = Cursors.Arrow,
				ToolTip = behaviour.Length > 0 ? StatementText + "\n" + behaviour : StatementText
			};
			// The text area would otherwise move the caret and start a selection
			glyph.MouseLeftButtonDown += (sender, e) => e.Handled = true;
			glyph.MouseLeftButtonUp += (sender, e) => {
				e.Handled = true;
				Remove();
			};
			glyph.MouseRightButtonDown += (sender, e) => e.Handled = true;
			glyph.MouseRightButtonUp += (sender, e) => {
				e.Handled = true;
				OpenEditor(glyph, PlacementMode.Bottom);
			};
			return glyph;
		}

		/// <summary>Removes the breakpoint, also from a running debug session.</summary>
		public void Remove()
		{
			var fileName = this.FileName;
			int line = this.LineNumber;
			SD.BookmarkManager.RemoveMark(this);
			ICSharpCode.SharpDevelop.Services.WindowsDebugger.BreakpointsChanged(fileName, line);
		}

		/// <summary>Opens the condition, hit count and log message editor next to an element showing this breakpoint.</summary>
		public void OpenEditor(UIElement target, PlacementMode placement)
		{
			var popup = new BreakpointEditorPopup(this) {
				MinWidth = 300,
				StaysOpen = false,
				Placement = placement,
				PlacementTarget = target
			};
			// What was edited reaches a running session when the editor closes
			popup.Closed += delegate { ICSharpCode.SharpDevelop.Services.WindowsDebugger.BreakpointsChanged(this.FileName, this.LineNumber); };
			popup.IsOpen = true;
		}
		#endregion

		int GetResolvedEndOffset()
		{
			if (resolvedEnd.IsEmpty) return -1;
			if (resolvedEndAnchor == null || resolvedEndDocument != this.Document) {
				resolvedEndAnchor = null;
				resolvedEndDocument = this.Document;
				if (resolvedEnd.Line > this.Document.LineCount) return -1;
				IDocumentLine endLine = this.Document.GetLineByNumber(resolvedEnd.Line);
				resolvedEndAnchor = this.Document.CreateAnchor(Math.Min(endLine.EndOffset, endLine.Offset + resolvedEnd.Column - 1));
			}
			return resolvedEndAnchor.IsDeleted ? -1 : resolvedEndAnchor.Offset;
		}
		
		[DefaultValue(true)]
		public virtual bool IsHealthy {
			get {
				return isHealthy;
			}
			set {
				if (isHealthy != value) {
					isHealthy = value;
					Redraw();
				}
			}
		}
		
		[DefaultValue(true)]
		public virtual bool IsEnabled {
			get {
				return isEnabled;
			}
			set {
				if (isEnabled != value) {
					isEnabled = value;
					if (IsEnabledChanged != null)
						IsEnabledChanged(this, EventArgs.Empty);
					Redraw();
				}
			}
		}
		
		public event EventHandler IsEnabledChanged;
		
		/// <summary>
		/// parameter-less ctor is necessary for deserialization
		/// </summary>
		public BreakpointBookmark()
		{
		}
		
		public BreakpointBookmark(FileName fileName, TextLocation location)
		{
			this.Location = location;
			this.FileName = fileName;
		}
		
		public static IImage BreakpointImage {
			get { return SD.ResourceService.GetImage("Bookmarks.Breakpoint"); }
		}
		public static IImage BreakpointConditionalImage {
			get {  return SD.ResourceService.GetImage("Bookmarks.BreakpointConditional"); }
		}
		public static IImage DisabledBreakpointImage {
			get { return SD.ResourceService.GetImage("Bookmarks.DisabledBreakpoint"); }
		}
		public static IImage UnhealthyBreakpointImage {
			get { return SD.ResourceService.GetImage("Bookmarks.UnhealthyBreakpoint"); }
		}
		public static IImage UnhealthyBreakpointConditionalImage {
			get { return SD.ResourceService.GetImage("Bookmarks.UnhealthyBreakpointConditional"); }
		}
		
		public override IImage Image {
			get {
				bool hasCondition = !string.IsNullOrEmpty(this.Condition) || !string.IsNullOrEmpty(this.HitCondition);
				if (!this.IsEnabled)
					return DisabledBreakpointImage;
				else if (this.IsHealthy)
					return hasCondition ? BreakpointConditionalImage : BreakpointImage;
				else
					return hasCondition ? UnhealthyBreakpointConditionalImage : UnhealthyBreakpointImage;
			}
		}
		
		protected override ITextMarker CreateMarker(ITextMarkerService markerService)
		{
			GetMarkedRange(out int start, out int end);
			ITextMarker marker = markerService.Create(start, end - start);
			IHighlighter highlighter = this.Document.GetService(typeof(IHighlighter)) as IHighlighter;
			marker.BackgroundColor = BookmarkBase.BreakpointDefaultBackground;
			marker.MarkerColor = BookmarkBase.BreakpointScrollBarColor;
			marker.MarkerTypes = TextMarkerTypes.CircleInScrollBar;
			
			if (highlighter != null) {
				var color = highlighter.GetNamedColor(BookmarkBase.BreakpointMarkerName);
				if (color != null) {
					marker.BackgroundColor = color.Background?.GetColor(null) ?? BookmarkBase.BreakpointDefaultBackground;
					marker.MarkerColor = color.Background?.GetColor(null) ?? BookmarkBase.BreakpointScrollBarColor;
					marker.ForegroundColor = color.Foreground?.GetColor(null);
				}
			}
			return marker;
		}
		
		public override string ToString()
		{
			return isColumnBreakpoint
				? string.Format("{0} @{1},{2}", this.FileName, this.LineNumber, this.ColumnNumber)
				: string.Format("{0} @{1}", this.FileName, this.LineNumber);
		}
		
		public override bool DisplaysTooltip {
			get { return true; }
		}

		public override object CreateTooltipContent()
		{
			return new BreakpointEditorPopup(this) {
				MinWidth = 300,
				StaysOpen = false
			};
		}

		/// <summary>
		/// Right-clicking a breakpoint marker opens the same condition/hit-count editor the hover
		/// tooltip shows (<see cref="CreateTooltipContent"/>), but as a deliberately-opened, click-
		/// to-dismiss popup rather than a hover tooltip - the discoverable "click the breakpoint to
		/// configure it" interaction, matching common IDE convention. Left-click keeps its existing
		/// toggle/remove behavior from <see cref="BookmarkBase.MouseUp"/>.
		/// </summary>
		public override void MouseDown(MouseButtonEventArgs e)
		{
			if (e.ChangedButton == MouseButton.Right) {
				var target = e.OriginalSource as UIElement;
				// The margin shows one icon for the line: with several breakpoints there, ask which one is meant
				if (Neighbours.Any())
					BreakpointLinePopup.Show(this, target);
				else
					OpenEditor(target, PlacementMode.MousePoint);
				e.Handled = true;
			}
		}

		/// <summary>
		/// A click on the margin icon removes the line's breakpoint. Where the line holds several, the icon stands for
		/// all of them and the click lists them instead: removing them all at once would be an expensive slip.
		/// </summary>
		public override void MouseUp(MouseButtonEventArgs e)
		{
			if (e.ChangedButton == MouseButton.Left && Neighbours.Any()) {
				BreakpointLinePopup.Show(this, e.OriginalSource as UIElement);
				e.Handled = true;
				return;
			}
			if (e.ChangedButton == MouseButton.Left && CanToggle) {
				Remove();
				e.Handled = true;
				return;
			}
			base.MouseUp(e);
		}
	}
}
