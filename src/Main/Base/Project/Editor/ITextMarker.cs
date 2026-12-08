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
using System.Windows;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// Represents a text marker.
	/// </summary>
	public interface ITextMarker
	{
		/// <summary>
		/// Gets the start offset of the marked text region.
		/// </summary>
		int StartOffset { get; }
		
		/// <summary>
		/// Gets the end offset of the marked text region.
		/// </summary>
		int EndOffset { get; }
		
		/// <summary>
		/// Gets the length of the marked region.
		/// </summary>
		int Length { get; }
		
		/// <summary>
		/// Deletes the text marker.
		/// </summary>
		void Delete();
		
		/// <summary>
		/// Gets whether the text marker was deleted.
		/// </summary>
		bool IsDeleted { get; }
		
		/// <summary>
		/// Event that occurs when the text marker is deleted.
		/// </summary>
		event EventHandler Deleted;
		
		/// <summary>
		/// Gets/Sets the background color.
		/// </summary>
		Color? BackgroundColor { get; set; }
		
		/// <summary>
		/// Gets/Sets the foreground color.
		/// </summary>
		Color? ForegroundColor { get; set; }
		
		/// <summary>
		/// Gets/Sets the font weight.
		/// </summary>
		FontWeight? FontWeight { get; set; }
		
		/// <summary>
		/// Gets/Sets the font style.
		/// </summary>
		FontStyle? FontStyle { get; set; }
		
		/// <summary>
		/// Gets/Sets the type of the marker. Use TextMarkerType.None for normal markers.
		/// </summary>
		TextMarkerTypes MarkerTypes { get; set; }
		
		/// <summary>
		/// Gets/Sets the color of the marker.
		/// </summary>
		Color MarkerColor { get; set; }
		
		/// <summary>
		/// Gets/Sets an object with additional data for this text marker.
		/// </summary>
		object Tag { get; set; }
		
		/// <summary>
		/// Gets/Sets an object that will be displayed as tooltip in the text editor.
		/// </summary>
		object ToolTip { get; set; }
	}
	
	[Flags]
	public enum TextMarkerTypes
	{
		/// <summary>
		/// Use no marker
		/// </summary>
		None = 0x0000,
		/// <summary>
		/// Use squiggly underline marker
		/// </summary>
		SquigglyUnderline = 0x001,
		/// <summary>
		/// Normal underline.
		/// </summary>
		NormalUnderline = 0x002,
		/// <summary>
		/// Dotted underline.
		/// </summary>
		DottedUnderline = 0x004,
		
		/// <summary>
		/// Horizontal line in the scroll bar.
		/// </summary>
		LineInScrollBar = 0x0100,
		/// <summary>
		/// Small triangle in the scroll bar, pointing to the right.
		/// </summary>
		ScrollBarRightTriangle = 0x0400,
		/// <summary>
		/// Small triangle in the scroll bar, pointing to the left.
		/// </summary>
		ScrollBarLeftTriangle = 0x0800,
		/// <summary>
		/// Small circle in the scroll bar.
		/// </summary>
		CircleInScrollBar = 0x1000
	}
	
	[DocumentService]
	public interface ITextMarkerService
	{
		/// <summary>
		/// Creates a new text marker. The text marker will be invisible at first,
		/// you need to set one of the Color properties to make it visible.
		/// </summary>
		ITextMarker Create(int startOffset, int length);
		
		/// <summary>
		/// Gets the list of text markers.
		/// </summary>
		IEnumerable<ITextMarker> TextMarkers { get; }
		
		/// <summary>
		/// Removes the specified text marker.
		/// </summary>
		void Remove(ITextMarker marker);
		
		/// <summary>
		/// Removes all text markers that match the condition.
		/// </summary>
		void RemoveAll(Predicate<ITextMarker> predicate);
		
		/// <summary>
		/// Finds all text markers at the specified offset.
		/// </summary>
		IEnumerable<ITextMarker> GetMarkersAtOffset(int offset);
	}

	/// <summary>A text marker that can also change its text's font family and size (the AvalonEdit editor's markers).</summary>
	public interface ITextMarkerFont
	{
		/// <summary>The family the marked text is drawn in; null for the editor's.</summary>
		FontFamily FontFamily { get; set; }

		/// <summary>The marked text's size in device-independent pixels; null for the editor's.</summary>
		double? FontSize { get; set; }
	}

	/// <summary>
	/// A text marker that can draw a box around its text and be drawn above or below other markers (the AvalonEdit
	/// editor's markers).
	/// </summary>
	public interface ITextMarkerBorder
	{
		/// <summary>The box's color; null draws no box.</summary>
		Color? BorderColor { get; set; }

		/// <summary>The box's line width in device-independent pixels.</summary>
		double BorderThickness { get; set; }

		/// <summary>
		/// Alternating dash and gap lengths in multiples of <see cref="BorderThickness"/>, as WPF's DashStyle.Dashes; null
		/// or empty for a solid line.
		/// </summary>
		double[] BorderDashes { get; set; }

		/// <summary>Markers with a higher z-index are drawn later, above those with a lower one.</summary>
		int ZIndex { get; set; }
	}

	/// <summary>Geometry of <see cref="ITextMarkerBorder"/> boxes.</summary>
	public static class TextMarkerBorders
	{
		/// <summary>
		/// Splits the line from <paramref name="start"/> to <paramref name="end"/> into the dashes of
		/// <paramref name="dashes"/> (see <see cref="ITextMarkerBorder.BorderDashes"/>); a solid line is one segment. The
		/// segments are drawn with a plain pen: ProGPU draws dashed strokes but cannot hit test one (not_implemented), and
		/// LibreWPF throws that as "Native stroke query failed" when the text view is hit tested.
		/// </summary>
		public static IEnumerable<(Point Start, Point End)> DashSegments(Point start, Point end, double thickness, double[] dashes)
		{
			Vector edge = end - start;
			double length = edge.Length;
			if (dashes == null || dashes.Length == 0 || length == 0 || !(thickness > 0) || dashes.Sum(d => Math.Max(0, d)) <= 0) {
				yield return (start, end);
				yield break;
			}
			Vector unit = edge / length;
			double at = 0;
			// Even counts are dashes and odd ones gaps; an odd-length pattern alternates on its repeat, as in WPF.
			for (long k = 0; at < length; k++) {
				double step = Math.Max(0, dashes[k % dashes.Length]) * thickness;
				if (k % 2 == 0) {
					// A zero-length dash is a dot: one thickness long, as a round-capped pen would draw it.
					double dash = Math.Min(Math.Max(step, thickness), length - at);
					yield return (start + unit * at, start + unit * (at + dash));
					step = Math.Max(step, thickness);
				}
				at += step;
			}
		}
	}
}
