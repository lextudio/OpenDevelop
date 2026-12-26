// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>The source of a design beside it in a split document.</summary>
public static class SourcePane
{
	/// <summary>Shows the text of the design in the source pane. The pane loads it anyway when it becomes the active view, but until then it
	/// would show the text from before the edit. The caret and the scroll position stay; nothing happens in a document that is not split.</summary>
	/// <param name="isShown">Whether a view is on the screen; tests, which have no window, give their own answer.</param>
	public static void ShowText(OpenedFile? file, IViewContent designer, string text, Func<IViewContent, bool>? isShown = null)
	{
		// The source has become the active view meanwhile: its text counts now.
		if (file == null || file.CurrentView != designer)
			return;
		isShown ??= view => (view.Control as UIElement)?.IsVisible == true;
		foreach (var view in file.RegisteredViewContents.ToArray()) {
			if (view == designer || !isShown(view))
				continue;
			LoadInto(file, view, text);
		}
	}

	static void LoadInto(OpenedFile file, IViewContent view, string text)
	{
		try {
			if ((view.GetService(typeof(IFileDocumentProvider)) as IFileDocumentProvider)?.GetDocumentForFile(file) is not { } document || document.Text == text)
				return;
			using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text), writable: false);
			view.Load(file, stream);
		} catch (Exception exception) {
			// The edit is made, and the pane loads the text when it is activated.
			LoggingService.Warn("The source pane could not show the text of the design.", exception);
		}
	}
}
