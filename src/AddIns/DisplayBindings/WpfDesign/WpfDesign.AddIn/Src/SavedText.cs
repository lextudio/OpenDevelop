// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable
using System;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>The text that the file on the disk has, as far as a view can tell from what it loaded and wrote. Undo and Redo can lead back
	/// to it, and then the file has no unsaved change, as in the source editor.</summary>
	public sealed class SavedText : IDisposable
	{
		readonly OpenedFile file;
		readonly IViewContent view;
		// What the view last loaded or wrote; that is also done in memory, when another view becomes the active one.
		string? exchanged;
		string? saved;

		public SavedText(OpenedFile file, IViewContent view)
		{
			this.file = file;
			this.view = view;
			file.IsDirtyChanged += OnDirtyChanged;
		}

		void OnDirtyChanged(object? sender, EventArgs e)
		{
			// Another view that saves writes a text which this one has not seen.
			if (!file.IsDirty)
				saved = file.CurrentView == view ? exchanged : null;
		}

		/// <summary>The view has loaded this text or written it.</summary>
		public void Exchanged(string text)
		{
			exchanged = text;
			if (!file.IsDirty)
				saved = text;
		}

		/// <summary>Undo or Redo has led to this text, and the other views have it.</summary>
		public void SteppedTo(string text)
		{
			if (text != saved)
				return;
			exchanged = text;
			file.IsDirty = false;
		}

		public void Dispose() => file.IsDirtyChanged -= OnDirtyChanged;
	}
}
