using System;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using Debugger.AddIn.Breakpoints;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class LigatureEditingTests : IDisposable
{
	public LigatureEditingTests() => SD.InitializeForUnitTests();
	public void Dispose() => SD.TearDownForUnitTests();

	[Theory]
	[InlineData("ab\ncd", 2, 1, 0)] // only the line break: nothing of the next line
	[InlineData("ab\r\ncd", 2, 2, 0)]
	[InlineData("ab\ncd", 0, 3, 2)]
	[InlineData("ab\ncd", 0, 2, 2)]
	[InlineData("ab\ncd", 1, 3, 3)] // goes on in the next line
	[InlineData("ab\n\ncd", 0, 4, 3)]
	[InlineData("ab", 1, 1, 1)]
	public void Underline_leaves_out_the_line_break_at_the_end(string text, int start, int length, int expected)
	{
		var underlined = TextMarkerService.GetUnderlinedText(new TextDocument(text), new TextSegment { StartOffset = start, Length = length });
		Assert.Equal((start, expected), (underlined.Offset, underlined.Length));
	}

	[UIFact]
	public void Breakpoint_marker_uses_theme_defaults_without_recoloring_text()
	{
		var document = new TextDocument("const answer = 42;");
		var markers = new TextMarkerService(document);
		document.GetService<IServiceContainer>().AddService(typeof(ITextMarkerService), markers);
		var bookmark = new BreakpointBookmark { Location = new TextLocation(1, 1), Document = document };
		try {
			SD.PropertyService.Set("SharpDevelop.IdeTheme", "Light");
			bookmark.SetMarker();
			var light = Assert.Single(markers.TextMarkers);
			Assert.Equal(Color.FromRgb(0xFB, 0xE9, 0xE9), light.BackgroundColor);
			Assert.Null(light.ForegroundColor);
			Assert.Equal(BookmarkBase.BreakpointScrollBarColor, light.MarkerColor);
			SD.PropertyService.Set("SharpDevelop.IdeTheme", "Dark");
			bookmark.SetMarker();
			var dark = Assert.Single(markers.TextMarkers);
			Assert.Equal(Color.FromRgb(0x40, 0x28, 0x28), dark.BackgroundColor);
			Assert.Null(dark.ForegroundColor);
			var customization = new CustomizedHighlightingColor { Name = BookmarkBase.BreakpointMarkerName, Foreground = Colors.White };
			using var highlighter = new CustomizingHighlighter(new MultiHighlighter(document), new[] { customization });
			document.GetService<IServiceContainer>().AddService(typeof(IHighlighter), highlighter);
			bookmark.SetMarker();
			var foregroundOnly = Assert.Single(markers.TextMarkers);
			Assert.Equal(Color.FromRgb(0x40, 0x28, 0x28), foregroundOnly.BackgroundColor);
			Assert.Equal(Colors.White, foregroundOnly.ForegroundColor);
			customization.Background = Colors.DarkRed;
			bookmark.SetMarker();
			Assert.Equal(Colors.DarkRed, Assert.Single(markers.TextMarkers).BackgroundColor);
		} finally {
			bookmark.Document = null;
			SD.PropertyService.Set("SharpDevelop.IdeTheme", "Light");
		}
	}

	[UIFact]
	public void Execution_marker_is_drawn_over_breakpoint_even_when_created_first()
	{
		var editor = new TextEditor { Text = "const answer = 42;", FontSize = 20 };
		var markers = new TextMarkerService(editor.Document);
		editor.TextArea.TextView.BackgroundRenderers.Add(markers);
		markers.Create(0, editor.Document.TextLength).BackgroundColor = Colors.Yellow;
		var breakpoint = markers.Create(0, editor.Document.TextLength);
		breakpoint.BackgroundColor = Colors.MistyRose;
		breakpoint.MarkerTypes = TextMarkerTypes.CircleInScrollBar;
		editor.Measure(new Size(500, 100));
		editor.Arrange(new Rect(0, 0, 500, 100));
		editor.UpdateLayout();
		var view = editor.TextArea.TextView;
		view.Measure(new Size(500, 100));
		view.Arrange(new Rect(0, 0, 500, 100));
		view.UpdateLayout();
		view.EnsureVisualLines();
		var visual = new DrawingVisual();
		using (var context = visual.RenderOpen())
			markers.Draw(view, context);
		var drawings = visual.Drawing.Children.Cast<GeometryDrawing>().ToArray();
		Assert.Equal(2, drawings.Length);
		Assert.Equal(Colors.MistyRose, Assert.IsType<SolidColorBrush>(drawings[0].Brush).Color);
		Assert.Equal(Colors.Yellow, Assert.IsType<SolidColorBrush>(drawings[1].Brush).Color);
		Assert.Equal(KnownLayer.Selection, markers.Layer);
		editor.TextArea.SelectionBrush = Brushes.CornflowerBlue;
		editor.Select(0, 5);
		view.EnsureVisualLines();
		var selectionLayer = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(view))
			.Select(i => VisualTreeHelper.GetChild(view, i))
			.Single(child => child.GetType().Name == "SelectionLayer");
		var selectionDrawing = new DrawingVisual();
		using (var context = selectionDrawing.RenderOpen())
			selectionLayer.GetType().GetMethod("OnRender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
				.Invoke(selectionLayer, new object[] { context });
		var selectionDrawings = selectionDrawing.Drawing.Children.Cast<GeometryDrawing>().ToArray();
		Assert.Equal(Colors.CornflowerBlue, Assert.IsType<SolidColorBrush>(selectionDrawings[^1].Brush).Color);
	}

	[UIFact]
	public void Breakpoint_background_has_one_outline_for_a_formatted_line()
	{
		var editor = new TextEditor { Text = "const answer = 42;", FontSize = 20 };
		var markers = new TextMarkerService(editor.Document);
		editor.TextArea.TextView.LineTransformers.Add(markers);
		var breakpoint = markers.Create(0, editor.Document.TextLength);
		breakpoint.BackgroundColor = Colors.Red;
		breakpoint.MarkerTypes = TextMarkerTypes.CircleInScrollBar;
		markers.Create(6, 6).ForegroundColor = Colors.Blue;
		editor.Measure(new Size(500, 100));
		editor.Arrange(new Rect(0, 0, 500, 100));
		editor.UpdateLayout();
		var view = editor.TextArea.TextView;
		view.Measure(new Size(500, 100));
		view.Arrange(new Rect(0, 0, 500, 100));
		view.UpdateLayout();
		view.EnsureVisualLines();
		var visual = new DrawingVisual();
		using (var context = visual.RenderOpen())
			markers.Draw(view, context);
		var drawing = Assert.IsType<GeometryDrawing>(Assert.Single(visual.Drawing.Children));
		var geometry = Assert.IsType<PathGeometry>(drawing.Geometry);
		Assert.Single(geometry.Figures);
	}

	[UIFact]
	public void Ligature_line_preserves_caret_hit_testing_and_selection_geometry()
	{
		var root = new DirectoryInfo(AppContext.BaseDirectory);
		while (root != null && !File.Exists(Path.Combine(root.FullName, "data", "fonts", "OpenMono", "OpenMono-Regular.ttf")))
			root = root.Parent;
		Assert.NotNull(root);
		var fontDirectory = Path.Combine(root!.FullName, "data", "fonts", "OpenMono");
		var editor = new TextEditor { Text = "a=>b !== c", FontSize = 24 };
		var options = new CodeEditorOptions { EnableFontLigatures = true };
		options.BindToTextEditor(editor);
		editor.FontFamily = new FontFamily(new Uri(fontDirectory + Path.DirectorySeparatorChar), "./#OpenMono");
		editor.Measure(new Size(500, 100));
		editor.Arrange(new Rect(0, 0, 500, 100));
		editor.UpdateLayout();
		var view = editor.TextArea.TextView;
		view.Measure(new Size(500, 100));
		view.Arrange(new Rect(0, 0, 500, 100));
		view.UpdateLayout();
		view.EnsureVisualLines();
		for (int column = 1; column <= editor.Text.Length + 1; column++) {
			var position = new TextViewPosition(1, column);
			var point = view.GetVisualPosition(position, VisualYPosition.LineMiddle);
			var hit = view.GetPosition(point);
			Assert.True(hit.HasValue);
			Assert.Equal(column, hit.Value.Column);
		}
		editor.Select(1, 2);
		Assert.Equal("=>", editor.SelectedText);
		view.EnsureVisualLines();
		var rectangles = BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = 1, Length = 2 }).ToArray();
		Assert.NotEmpty(rectangles);
		Assert.All(rectangles, rectangle => Assert.True(rectangle.Width > 0 && rectangle.Height > 0));
		var search = SearchPanel.Install(editor);
		try {
			search.Open();
			search.SearchPattern = "!==";
			Assert.Equal("!==", editor.SelectedText);
			view.EnsureVisualLines();
			var renderer = Assert.Single(view.BackgroundRenderers, r => r.GetType().Name == "SearchResultBackgroundRenderer");
			var visual = new DrawingVisual();
			using (var context = visual.RenderOpen())
				renderer.Draw(view, context);
			var bounds = visual.Drawing.Bounds;
			Assert.True(bounds.Width > 0 && bounds.Height > 0);
			var matchStart = view.GetVisualPosition(new TextViewPosition(1, 6), VisualYPosition.LineMiddle);
			var matchEnd = view.GetVisualPosition(new TextViewPosition(1, 9), VisualYPosition.LineMiddle);
			Assert.InRange(bounds.Left, matchStart.X - 2, matchStart.X + 2);
			Assert.InRange(bounds.Right, matchEnd.X - 2, matchEnd.X + 2);
		} finally {
			search.Uninstall();
			// These options hear of each change of the editor options of the process, also in a later test with another UI thread.
			editor.Options = new TextEditorOptions();
		}
	}
}
