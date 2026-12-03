using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class LigatureEditingTests : IDisposable
{
	public LigatureEditingTests() => SD.InitializeForUnitTests();
	public void Dispose() => SD.TearDownForUnitTests();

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
		}
	}
}
