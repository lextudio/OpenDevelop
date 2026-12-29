using System;
using System.IO;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

// OpenedFile.SaveCopyToDisk (behind DocumentsExtensibility.SaveDocumentCopyAsync, VS's SaveCopy).
public class OpenedFileSaveCopyTests
{
	// A view holding unsaved text, as an editor does.
	class TextView : AbstractViewContent
	{
		public string Text = "";
		public override object Control => null!;
		public override void Load(OpenedFile file, Stream stream) => Text = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream)
		{
			var writer = new StreamWriter(stream);
			writer.Write(Text);
			writer.Flush();
		}
	}

	sealed class WholeFileView : TextView, IWholeFileView
	{
	}

	sealed class DocumentView : TextView, IFileDocumentProvider
	{
		public IDocument GetDocumentForFile(OpenedFile file) => new TextDocument(Text);
		public override object? GetService(Type serviceType) => serviceType == typeof(IFileDocumentProvider) ? this : null;
	}

	// A conflict resolved in the merge tab, while the file was open in an editor too: the editor's text went to disk.
	[Theory]
	[InlineData(true, "merged")]
	[InlineData(false, "typed")] // a designer, which has no text of its own
	public void Saving_TakesTheEditorsText_UnlessTheCurrentViewEditsTheWholeFile(bool isWholeFile, string expected)
	{
		string folder = Directory.CreateTempSubdirectory("od-save-view-").FullName;
		try {
			string path = Path.Combine(folder, "a.cs");
			File.WriteAllText(path, "old");
			var file = new SimpleOpenedFile(path);
			var editor = new DocumentView();
			TextView other = isWholeFile ? new WholeFileView() : new TextView();
			file.RegisterView(editor);
			file.RegisterView(other);
			file.SwitchedToView(editor);
			file.SwitchedToView(other);
			editor.Text = "typed";
			other.Text = "merged";

			FileName copy = FileName.Create(Path.Combine(folder, "copy.cs"));
			file.SaveCopyToDisk(copy);

			Assert.Equal(expected, File.ReadAllText(copy));
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public void SaveCopyToDisk_WritesTheViewsUnsavedText()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-save-copy-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			var file = new SimpleOpenedFile(Path.Combine(folder, "a.txt"));
			file.SetData(new byte[] { (byte)'o', (byte)'l', (byte)'d' });
			var view = new TextView();
			file.RegisterView(view);
			file.SwitchedToView(view);
			Assert.Equal("old", view.Text);
			view.Text = "edited";
			FileName copy = FileName.Create(Path.Combine(folder, "copy.txt"));

			file.SaveCopyToDisk(copy);

			Assert.Equal("edited", File.ReadAllText(copy));
			Assert.Equal(Path.Combine(folder, "a.txt"), (string)file.FileName);
			Assert.False(File.Exists(Path.Combine(folder, "a.txt")));
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public void ANameThatDiffersInCaseOnly_IsANewOne()
	{
		var file = new SimpleOpenedFile(Path.Combine(Path.GetTempPath(), "Same.cs"));
		int changes = 0;
		file.FileNameChanged += (_, _) => changes++;

		file.FileName = FileName.Create(Path.Combine(Path.GetTempPath(), "same.cs"));
		file.FileName = FileName.Create(Path.Combine(Path.GetTempPath(), "same.cs"));

		Assert.Equal("same.cs", Path.GetFileName((string)file.FileName));
		Assert.Equal(1, changes);
	}

	[Fact]
	public void SaveCopyToDisk_WritesTheContent_AndKeepsTheFilesNameAndDirtyState()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-save-copy-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			var file = new SimpleOpenedFile(Path.Combine(folder, "a.txt"));
			file.SetData(new byte[] { (byte)'h', (byte)'i' });
			file.MakeDirty();
			FileName copy = FileName.Create(Path.Combine(folder, "copy.txt"));

			file.SaveCopyToDisk(copy);

			Assert.Equal("hi", File.ReadAllText(copy));
			Assert.Equal(Path.Combine(folder, "a.txt"), (string)file.FileName);
			Assert.True(file.IsDirty);
			Assert.False(File.Exists(Path.Combine(folder, "a.txt")));
			Assert.Throws<ArgumentNullException>(() => file.SaveCopyToDisk(null!));
		} finally {
			Directory.Delete(folder, true);
		}
	}
}
