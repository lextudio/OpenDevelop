using System;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

// OpenedFile.SaveCopyToDisk (behind DocumentsExtensibility.SaveDocumentCopyAsync, VS's SaveCopy).
public class OpenedFileSaveCopyTests
{
	// A view holding unsaved text, as an editor does.
	sealed class TextView : AbstractViewContent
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
