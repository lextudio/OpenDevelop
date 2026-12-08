using System;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

// OpenedFile.SaveCopyToDisk (behind DocumentsExtensibility.SaveDocumentCopyAsync, VS's SaveCopy).
public class OpenedFileSaveCopyTests
{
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
