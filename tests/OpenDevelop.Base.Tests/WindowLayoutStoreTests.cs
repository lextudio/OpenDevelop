using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The window layouts the user saves (Window > Save Window Layout): what the store keeps, and what it takes over from the
// user-defined layouts of earlier versions, whose editor lost the ones it did not list.
public sealed class WindowLayoutStoreTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("window-layouts-").FullName;

	public void Dispose() => Directory.Delete(folder, recursive: true);

	WindowLayoutStore Store => new(Path.Combine(folder, "saved"));

	static Action<string> Content(string text) => file => File.WriteAllText(file, text);

	string[] Names => Store.Layouts.Select(layout => layout.Name).ToArray();

	string Read(string name) => File.ReadAllText(Store.GetPath(Store.Find(name)!));

	[Fact]
	public void SavingASecondLayoutKeepsTheFirst()
	{
		Assert.Empty(Store.Layouts);
		Store.Save("Writing", Content("a"));
		Store.Save(" Review ", Content("b"));

		Assert.Equal(new[] { "Writing", "Review" }, Names);
		Assert.Equal("a", Read("writing"));
		Assert.Equal("b", Read("Review"));
	}

	[Fact]
	public void SavingUnderTheSameNameReplacesIt()
	{
		Store.Save("Writing", Content("a"));
		Store.Save("WRITING", Content("b"));

		Assert.Equal(new[] { "Writing" }, Names);
		Assert.Equal("b", Read("Writing"));
	}

	[Fact]
	public void AFailedSaveKeepsTheOldLayout()
	{
		Store.Save("Writing", Content("a"));

		Assert.Throws<IOException>(() => Store.Save("Writing", file => { File.WriteAllText(file, "half"); throw new IOException(); }));
		Assert.Throws<IOException>(() => Store.Save("New", _ => throw new IOException()));

		Assert.Equal(new[] { "Writing" }, Names);
		Assert.Equal("a", Read("Writing"));
		Assert.Empty(Directory.GetFiles(Path.Combine(folder, "saved"), "*.tmp"));
	}

	[Fact]
	public void RenameRefusesTheNameOfAnotherLayout()
	{
		Store.Save("A", Content("a"));
		Store.Save("B", Content("b"));

		Assert.False(Store.Rename("A", "b"));
		Assert.True(Store.Rename("A", "a")); // only its case
		Assert.True(Store.Rename("B", "C"));

		Assert.Equal(new[] { "a", "C" }, Names);
		Assert.Equal("b", Read("C"));
	}

	[Fact]
	public void DeleteRemovesOnlyThatLayout()
	{
		Store.Save("A", Content("a"));
		Store.Save("B", Content("b"));
		string file = Store.GetPath(Store.Find("A")!);

		Store.Delete("A");
		Store.Delete("unknown");

		Assert.Equal(new[] { "B" }, Names);
		Assert.False(File.Exists(file));
	}

	[Fact]
	public void MoveStaysWithinTheList()
	{
		foreach (string name in new[] { "A", "B", "C" })
			Store.Save(name, Content(name));

		Store.Move("C", -1);
		Assert.Equal(new[] { "A", "C", "B" }, Names);
		Store.Move("A", -1);
		Store.Move("B", 1);
		Assert.Equal(new[] { "A", "C", "B" }, Names);
	}

	[Fact]
	public void AnEmptyNameIsRefused() => Assert.Throws<ArgumentException>(() => Store.Save("  ", Content("a")));

	[Fact]
	public void LayoutsOfEarlierVersionsAreTakenOverOnceWithTheLostOnes()
	{
		File.WriteAllText(Path.Combine(folder, "LayoutConfig.xml"),
			"<LayoutConfig><Layout name=\"Mine\" file=\"abcdefgh.ij1.xml\" readonly=\"False\" /><Layout name=\"Gone\" file=\"missing1.xyz.xml\" readonly=\"False\" />" +
			"<Layout name=\"Outside\" file=\"../secret.xml\" readonly=\"False\" /></LayoutConfig>");
		File.WriteAllText(Path.Combine(folder, "abcdefgh.ij1.xml"), "mine");
		File.WriteAllText(Path.Combine(folder, "zzzzzzzz.zz9.xml"), "lost");
		File.WriteAllText(Path.Combine(folder, "Default.xml"), "a mode, not a saved layout");

		Store.ImportLegacyLayouts(folder, number => "Recovered " + number);

		Assert.Equal(new[] { "Mine", "Recovered 1" }, Names);
		Assert.Equal("mine", Read("Mine"));
		Assert.Equal("lost", Read("Recovered 1"));
		Assert.True(File.Exists(Path.Combine(folder, "abcdefgh.ij1.xml")));

		Store.Delete("Recovered 1");
		Store.ImportLegacyLayouts(folder, number => "Recovered " + number);
		Assert.Equal(new[] { "Mine" }, Names);
	}

	[Fact]
	public void ADamagedOldConfigurationStillRecoversTheFiles()
	{
		File.WriteAllText(Path.Combine(folder, "LayoutConfig.xml"), "<LayoutConfig><Lay");
		File.WriteAllText(Path.Combine(folder, "abcdefgh.ij1.xml"), "mine");

		Store.ImportLegacyLayouts(folder, number => "Recovered " + number);

		Assert.Equal(new[] { "Recovered 1" }, Names);
	}
}
