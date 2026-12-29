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
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Handles the text markers for a code editor.
	/// </summary>
	public sealed class TextMarkerService : DocumentColorizingTransformer, IBackgroundRenderer, ITextMarkerService, ITextViewConnect
	{
		TextSegmentCollection<TextMarker> markers;
		TextDocument document;
		
		public TextMarkerService(TextDocument document)
		{
			if (document == null)
				throw new ArgumentNullException("document");
			this.document = document;
			this.markers = new TextSegmentCollection<TextMarker>(document);
		}
		
		#region ITextMarkerService
		public ITextMarker Create(int startOffset, int length)
		{
			if (markers == null)
				throw new InvalidOperationException("Cannot create a marker when not attached to a document");
			
			int textLength = document.TextLength;
			if (startOffset < 0 || startOffset > textLength)
				throw new ArgumentOutOfRangeException("startOffset", startOffset, "Value must be between 0 and " + textLength);
			if (length < 0 || startOffset + length > textLength)
				throw new ArgumentOutOfRangeException("length", length, "length must not be negative and startOffset+length must not be after the end of the document");
			
			TextMarker m = new TextMarker(this, startOffset, length);
			markers.Add(m);
			// no need to mark segment for redraw: the text marker is invisible until a property is set
			return m;
		}
		
		public IEnumerable<ITextMarker> GetMarkersAtOffset(int offset)
		{
			if (markers == null)
				return Enumerable.Empty<ITextMarker>();
			else
				return markers.FindSegmentsContaining(offset);
		}
		
		public IEnumerable<ITextMarker> TextMarkers {
			get { return markers ?? Enumerable.Empty<ITextMarker>(); }
		}
		
		public void RemoveAll(Predicate<ITextMarker> predicate)
		{
			if (predicate == null)
				throw new ArgumentNullException("predicate");
			if (markers != null) {
				foreach (TextMarker m in markers.ToArray()) {
					if (predicate(m))
						Remove(m);
				}
			}
		}
		
		public void Remove(ITextMarker marker)
		{
			if (marker == null)
				throw new ArgumentNullException("marker");
			TextMarker m = marker as TextMarker;
			if (markers != null && markers.Remove(m)) {
				Redraw(m);
				m.OnDeleted();
			}
		}
		
		/// <summary>
		/// Redraws the specified text segment.
		/// </summary>
		internal void Redraw(ISegment segment)
		{
			foreach (var view in textViews) {
				view.Redraw(segment, DispatcherPriority.Normal);
			}
			if (RedrawRequested != null)
				RedrawRequested(this, EventArgs.Empty);
		}
		
		public event EventHandler RedrawRequested;
		#endregion
		
		#region DocumentColorizingTransformer
		protected override void ColorizeLine(DocumentLine line)
		{
			if (markers == null)
				return;
			int lineStart = line.Offset;
			int lineEnd = lineStart + line.Length;
			foreach (TextMarker marker in markers.FindOverlappingSegments(lineStart, line.Length).OrderBy(m => (m.MarkerTypes & TextMarkerTypes.CircleInScrollBar) == 0)) {
				Brush foregroundBrush = null;
				if (marker.ForegroundColor != null) {
					foregroundBrush = new SolidColorBrush(marker.ForegroundColor.Value);
					foregroundBrush.Freeze();
				}
				ChangeLinePart(
					Math.Max(marker.StartOffset, lineStart),
					Math.Min(marker.EndOffset, lineEnd),
					element => {
						if (foregroundBrush != null) {
							element.TextRunProperties.SetForegroundBrush(foregroundBrush);
						}
						Typeface tf = element.TextRunProperties.Typeface;
						if (marker.FontSize is double size && size > 0)
							element.TextRunProperties.SetFontRenderingEmSize(size);
						element.TextRunProperties.SetTypeface(new Typeface(
							marker.FontFamily ?? tf.FontFamily,
							marker.FontStyle ?? tf.Style,
							marker.FontWeight ?? tf.Weight,
							tf.Stretch
						));
					}
				);
			}
		}
		#endregion
		
		#region IBackgroundRenderer
		public KnownLayer Layer {
			get {
				// draw behind selection
				return KnownLayer.Selection;
			}
		}
		
		/// <summary>
		/// The marker without a line break at its end. An error at the end of a line, such as a missing semicolon, marks the break,
		/// since a marker has at least one character; the next line, where such a marker ends, has no part in it.
		/// </summary>
		public static ISegment GetUnderlinedText(TextDocument document, ISegment marker)
		{
			int end = Math.Min(marker.EndOffset, document.TextLength);
			var line = document.GetLineByOffset(end);
			if (end != line.Offset || end <= marker.Offset || line.PreviousLine == null)
				return marker;
			return new TextSegment { StartOffset = marker.Offset, EndOffset = Math.Max(marker.Offset, line.PreviousLine.EndOffset) };
		}

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			if (textView == null)
				throw new ArgumentNullException("textView");
			if (drawingContext == null)
				throw new ArgumentNullException("drawingContext");
			if (markers == null || !textView.VisualLinesValid)
				return;
			var visualLines = textView.VisualLines;
			if (visualLines.Count == 0)
				return;
			int viewStart = visualLines.First().FirstDocumentLine.Offset;
			int viewEnd = visualLines.Last().LastDocumentLine.EndOffset;
			foreach (TextMarker marker in markers.FindOverlappingSegments(viewStart, viewEnd - viewStart)
				.OrderBy(m => (m.MarkerTypes & TextMarkerTypes.CircleInScrollBar) == 0).ThenBy(m => m.ZIndex)) {
				if (marker.BackgroundColor != null) {
					BackgroundGeometryBuilder geoBuilder = new BackgroundGeometryBuilder();
					geoBuilder.AlignToWholePixels = true;
					geoBuilder.CornerRadius = 3;
					if ((marker.MarkerTypes & TextMarkerTypes.CircleInScrollBar) != 0) {
						// A breakpoint covers a whole document line. Text formatting can split that line into
						// several bounds; round the union for each wrapped visual row, not every text run.
						foreach (var row in BackgroundGeometryBuilder.GetRectsForSegment(textView, marker)
							.Where(rect => !rect.IsEmpty)
							.GroupBy(rect => (rect.Top, rect.Bottom))) {
							var bounds = row.First();
							foreach (var rect in row.Skip(1))
								bounds.Union(rect);
							geoBuilder.AddRectangle(textView, bounds);
							geoBuilder.CloseFigure();
						}
					} else {
						geoBuilder.AddSegment(textView, marker);
					}
					Geometry geometry = geoBuilder.CreateGeometry();
					if (geometry != null) {
						Color color = marker.BackgroundColor.Value;
						SolidColorBrush brush = new SolidColorBrush(color);
						brush.Freeze();
						drawingContext.DrawGeometry(brush, null, geometry);
					}
				}
				if (marker.BorderColor is Color borderColor && marker.BorderThickness > 0)
					DrawBorder(textView, drawingContext, marker, borderColor);
				var underlineMarkerTypes = TextMarkerTypes.SquigglyUnderline | TextMarkerTypes.NormalUnderline | TextMarkerTypes.DottedUnderline;
				if ((marker.MarkerTypes & underlineMarkerTypes) != 0) {
					foreach (Rect r in BackgroundGeometryBuilder.GetRectsForSegment(textView, GetUnderlinedText(textView.Document, marker))) {
						Point startPoint = r.BottomLeft;
						Point endPoint = r.BottomRight;
						
						Brush usedBrush = new SolidColorBrush(marker.MarkerColor);
						usedBrush.Freeze();
						if ((marker.MarkerTypes & TextMarkerTypes.SquigglyUnderline) != 0) {
							double offset = 2.5;
							
							int count = Math.Max((int)((endPoint.X - startPoint.X) / offset) + 1, 4);
							
							StreamGeometry geometry = new StreamGeometry();
							
							using (StreamGeometryContext ctx = geometry.Open()) {
								ctx.BeginFigure(startPoint, false, false);
								ctx.PolyLineTo(CreatePoints(startPoint, endPoint, offset, count).ToArray(), true, false);
							}
							
							geometry.Freeze();
							
							Pen usedPen = new Pen(usedBrush, 1);
							usedPen.Freeze();
							drawingContext.DrawGeometry(Brushes.Transparent, usedPen, geometry);
						}
						if ((marker.MarkerTypes & TextMarkerTypes.NormalUnderline) != 0) {
							Pen usedPen = new Pen(usedBrush, 1);
							usedPen.Freeze();
							drawingContext.DrawLine(usedPen, startPoint, endPoint);
						}
						if ((marker.MarkerTypes & TextMarkerTypes.DottedUnderline) != 0) {
							Pen usedPen = new Pen(usedBrush, 1);
							usedPen.DashStyle = DashStyles.Dot;
							usedPen.Freeze();
							drawingContext.DrawLine(usedPen, startPoint, endPoint);
						}
					}
				}
			}
		}
		
		/// <summary>
		/// Draws a box around each visual row of the marker, with a dashed pen when the marker has dashes.
		/// </summary>
		static void DrawBorder(TextView textView, DrawingContext drawingContext, TextMarker marker, Color color)
		{
			var brush = new SolidColorBrush(color);
			brush.Freeze();
			var pen = new Pen(brush, marker.BorderThickness);
			var dashes = marker.BorderDashes;
			if (dashes != null && dashes.Length > 0 && dashes.Any(d => d > 0)) {
				pen.DashStyle = new DashStyle(dashes, 0);
				// A zero-length dash is a dot: a square cap makes it one thickness long.
				if (dashes.Any(d => d == 0))
					pen.DashCap = PenLineCap.Square;
			}
			pen.Freeze();
			double half = marker.BorderThickness / 2;
			foreach (var row in BackgroundGeometryBuilder.GetRectsForSegment(textView, marker)
				.Where(rect => !rect.IsEmpty)
				.GroupBy(rect => (rect.Top, rect.Bottom))) {
				var bounds = row.First();
				foreach (var rect in row.Skip(1))
					bounds.Union(rect);
				// Inside the row, so a thick line does not cover the neighbouring rows.
				var box = new Rect(bounds.Left + half, bounds.Top + half, Math.Max(0, bounds.Width - 2 * half), Math.Max(0, bounds.Height - 2 * half));
				drawingContext.DrawRectangle(null, pen, box);
			}
		}

		IEnumerable<Point> CreatePoints(Point start, Point end, double offset, int count)
		{
			for (int i = 0; i < count; i++)
				yield return new Point(start.X + i * offset, start.Y - ((i + 1) % 2 == 0 ? offset : 0));
		}
		#endregion
		
		#region ITextViewConnect
		readonly List<TextView> textViews = new List<TextView>();
		
		void ITextViewConnect.AddToTextView(TextView textView)
		{
			if (textView != null && !textViews.Contains(textView)) {
				Debug.Assert(textView.Document == document);
				textViews.Add(textView);
			}
		}
		
		void ITextViewConnect.RemoveFromTextView(TextView textView)
		{
			if (textView != null) {
				Debug.Assert(textView.Document == document);
				textViews.Remove(textView);
			}
		}
		#endregion
	}
	
	public sealed class TextMarker : TextSegment, ITextMarker, ITextMarkerFont, ITextMarkerBorder
	{
		readonly TextMarkerService service;
		
		public TextMarker(TextMarkerService service, int startOffset, int length)
		{
			if (service == null)
				throw new ArgumentNullException("service");
			this.service = service;
			this.StartOffset = startOffset;
			this.Length = length;
			this.markerTypes = TextMarkerTypes.None;
		}
		
		public event EventHandler Deleted;
		
		public bool IsDeleted {
			get { return !this.IsConnectedToCollection; }
		}
		
		public void Delete()
		{
			service.Remove(this);
		}
		
		internal void OnDeleted()
		{
			if (Deleted != null)
				Deleted(this, EventArgs.Empty);
		}
		
		void Redraw()
		{
			service.Redraw(this);
		}
		
		Color? backgroundColor;
		
		public Color? BackgroundColor {
			get { return backgroundColor; }
			set {
				if (backgroundColor != value) {
					backgroundColor = value;
					Redraw();
				}
			}
		}
		
		Color? foregroundColor;
		
		public Color? ForegroundColor {
			get { return foregroundColor; }
			set {
				if (foregroundColor != value) {
					foregroundColor = value;
					Redraw();
				}
			}
		}
		
		FontFamily fontFamily;

		public FontFamily FontFamily {
			get { return fontFamily; }
			set {
				if (fontFamily != value) {
					fontFamily = value;
					Redraw();
				}
			}
		}

		double? fontSize;

		public double? FontSize {
			get { return fontSize; }
			set {
				if (fontSize != value) {
					fontSize = value;
					Redraw();
				}
			}
		}

		FontWeight? fontWeight;
		
		public FontWeight? FontWeight {
			get { return fontWeight; }
			set {
				if (fontWeight != value) {
					fontWeight = value;
					Redraw();
				}
			}
		}
		
		FontStyle? fontStyle;
		
		public FontStyle? FontStyle {
			get { return fontStyle; }
			set {
				if (fontStyle != value) {
					fontStyle = value;
					Redraw();
				}
			}
		}
		
		public object Tag { get; set; }
		
		TextMarkerTypes markerTypes;
		
		public TextMarkerTypes MarkerTypes {
			get { return markerTypes; }
			set {
				if (markerTypes != value) {
					markerTypes = value;
					Redraw();
				}
			}
		}
		
		Color markerColor;
		
		public Color MarkerColor {
			get { return markerColor; }
			set {
				if (markerColor != value) {
					markerColor = value;
					Redraw();
				}
			}
		}
		
		public object ToolTip { get; set; }

		Color? borderColor;

		public Color? BorderColor {
			get { return borderColor; }
			set {
				if (borderColor != value) {
					borderColor = value;
					Redraw();
				}
			}
		}

		double borderThickness = 1;

		public double BorderThickness {
			get { return borderThickness; }
			set {
				if (borderThickness != value) {
					borderThickness = value;
					Redraw();
				}
			}
		}

		double[] borderDashes;

		public double[] BorderDashes {
			get { return borderDashes; }
			set {
				borderDashes = value;
				Redraw();
			}
		}

		int zIndex;

		public int ZIndex {
			get { return zIndex; }
			set {
				if (zIndex != value) {
					zIndex = value;
					Redraw();
				}
			}
		}
	}
}
