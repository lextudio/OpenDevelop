using System;
using System.IO;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Where the files go that the user deletes.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class RecycleBinTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("od-recycle-bin-").FullName;

	public RecycleBinTests() => SD.InitializeForUnitTests();

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(directory, recursive: true);
	}

	string CreateFile(string name)
	{
		string file = Path.Combine(directory, name);
		File.WriteAllText(file, "text");
		return file;
	}

	[Fact]
	public void The_choice_is_open_until_the_user_makes_one()
	{
		Assert.Null(RecycleBin.Choice);
		RecycleBin.Choice = false;
		Assert.False(RecycleBin.Choice);
		RecycleBin.Choice = true;
		Assert.True(RecycleBin.Choice);
		RecycleBin.Choice = null;
		Assert.Null(RecycleBin.Choice);
	}

	[Theory, InlineData(null), InlineData(false)]
	public void Without_the_recycle_bin_a_file_and_a_folder_are_deleted(bool? choice)
	{
		RecycleBin.Choice = choice;
		string file = CreateFile("a.txt"), folder = Directory.CreateDirectory(Path.Combine(directory, "folder")).FullName;
		File.WriteAllText(Path.Combine(folder, "b.txt"), "text");
		RecycleBin.Delete(file, isDirectory: false);
		RecycleBin.Delete(folder, isDirectory: true);
		Assert.Empty(Directory.GetFileSystemEntries(directory));
	}

	[Fact]
	public void The_recycle_bin_takes_a_file_and_a_folder_with_its_content()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The temporary folder of Linux is often on a drive without a Trash.");
		string file = CreateFile("od test é 1.txt"), folder = Directory.CreateDirectory(Path.Combine(directory, "od test folder")).FullName;
		File.WriteAllText(Path.Combine(folder, "b.txt"), "content");

		string movedFile = RecycleBin.Move(file), movedFolder = RecycleBin.Move(folder + Path.DirectorySeparatorChar);

		Assert.Empty(Directory.GetFileSystemEntries(directory));
		// Only macOS tells the new place, from where the test takes them away again.
		if (OperatingSystem.IsMacOS()) {
			Assert.Equal("text", File.ReadAllText(movedFile));
			Assert.Equal("content", File.ReadAllText(Path.Combine(movedFolder, "b.txt")));
			File.Delete(movedFile);
			Directory.Delete(movedFolder, recursive: true);
		}
	}

	[Fact]
	public void What_the_recycle_bin_does_not_take_is_an_error()
		=> Assert.Throws<IOException>(() => RecycleBin.Move(Path.Combine(directory, "missing.txt")));
}
