using System.Xml.Linq;
using ICSharpCode.SharpDevelop.NuGet;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The Central Package Management install path edits Directory.Packages.props by hand (XDocument, layout
// preserved). These cover the branches the IDE journey does not: updating, appending, creating an
// ItemGroup, and not touching another configuration's conditional pin.
public sealed class CentralPackageVersionsFileTests : IDisposable
{
	[Fact]
	public void ReadEntriesKeepsConditionalVersionsForTheCallerToEvaluate()
	{
		var path = Write("<Project><ItemGroup><PackageVersion Include=\"Everywhere\" Version=\"1.0.0\" /></ItemGroup><ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\"><PackageVersion Include=\"OnlyNet8\" Version=\"2.0.0\" /></ItemGroup></Project>");

		var entries = CentralPackageVersionsFile.ReadEntries(path);

		Assert.False(entries.Single(entry => entry.Id == "Everywhere").IsConditional);
		Assert.True(entries.Single(entry => entry.Id == "OnlyNet8").IsConditional);
	}

	[Fact]
	public void ReadsBothItemGroupAndItemConditionsAsOneCumulativeCondition()
	{
		var path = Write("<Project><ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\"><PackageVersion Include=\"OnlyDebug\" Version=\"2.0.0\" Condition=\"'$(Configuration)' == 'Debug'\" /></ItemGroup></Project>");

		var entry = Assert.Single(CentralPackageVersionsFile.ReadEntries(path));

		Assert.Equal("('$(TargetFramework)' == 'net8.0') And ('$(Configuration)' == 'Debug')", entry.Condition);
	}

	[Fact]
	public void UpdatesOnlyThePinWithTheSelectedCumulativeCondition()
	{
		var path = Write("<Project><ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\"><PackageVersion Include=\"OnlyDebug\" Version=\"2.0.0\" Condition=\"'$(Configuration)' == 'Debug'\" /><PackageVersion Include=\"OnlyRelease\" Version=\"2.0.0\" Condition=\"'$(Configuration)' == 'Release'\" /></ItemGroup></Project>");

		CentralPackageVersionsFile.SetConditional(path, "OnlyDebug", "('$(TargetFramework)' == 'net8.0') And ('$(Configuration)' == 'Debug')", "3.0.0");

		var entries = CentralPackageVersionsFile.ReadEntries(path);
		Assert.Equal("3.0.0", entries.Single(entry => entry.Id == "OnlyDebug").Version);
		Assert.Equal("2.0.0", entries.Single(entry => entry.Id == "OnlyRelease").Version);
	}
	readonly string directory = Directory.CreateTempSubdirectory("cpm-props-").FullName;

	public void Dispose() => Directory.Delete(directory, recursive: true);

	string Write(string content)
	{
		var path = Path.Combine(directory, "Directory.Packages.props");
		File.WriteAllText(path, content.Replace("\r\n", "\n"));
		return path;
	}

	static string Normalize(string text) => text.Replace("\r\n", "\n");

	static IReadOnlyList<(string Include, string Version, bool Conditional)> Versions(string path) =>
		XDocument.Load(path).Descendants("PackageVersion")
			.Select(e => (
				(string)(e.Attribute("Include") ?? e.Attribute("Update")),
				(string)e.Attribute("Version"),
				e.Attribute("Condition") != null || e.Parent.Attribute("Condition") != null))
			.ToList();

	[Fact]
	public void UpdatesAnExistingEntryInPlace()
	{
		var path = Write("<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n    <PackageVersion Include=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.Set(path, "serilog", "3.1.0");

		Assert.Equal(
			"<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"3.1.0\" />\n    <PackageVersion Include=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n",
			Normalize(File.ReadAllText(path)));
	}

	[Fact]
	public void AppendsAfterTheLastEntryWithItsIndentation()
	{
		var path = Write("<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.Set(path, "Newtonsoft.Json", "13.0.3");

		Assert.Equal(
			"<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n    <PackageVersion Include=\"Newtonsoft.Json\" Version=\"13.0.3\" />\n  </ItemGroup>\n</Project>\n",
			Normalize(File.ReadAllText(path)));
	}

	[Fact]
	public void CreatesAnItemGroupWhenThereIsNoPackageVersion()
	{
		var path = Write("<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");

		CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0");

		var versions = Versions(path);
		Assert.Equal(("Serilog", "3.1.0", false), Assert.Single(versions));
		Assert.Contains("<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>", File.ReadAllText(path));
	}

	[Fact]
	public void RefusesToAddAnUnconditionalEntryWhenTheConditionalPinUsesAVersionElement()
	{
		var path = Write(
			"<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"serilog\" Condition=\"'$(TargetFramework)' == 'net8.0'\"><Version>2.0.0</Version></PackageVersion>\n  </ItemGroup>\n</Project>\n");
		var before = File.ReadAllText(path);

		Assert.Throws<InvalidOperationException>(() => CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0"));

		Assert.Equal(before, File.ReadAllText(path));
		Assert.Equal("2.0.0", Assert.Single(CentralPackageVersionsFile.ReadEntries(path)).Version);
	}

	[Fact]
	public void UpdatesAVersionElementInPlaceWhenTheConditionIsSelected()
	{
		var path = Write(
			"<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Condition=\"'$(TargetFramework)' == 'net8.0'\"><Version>2.0.0</Version></PackageVersion>\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.SetConditional(path, "Serilog", "'$(TargetFramework)' == 'net8.0'", "3.1.0");

		var text = File.ReadAllText(path);
		Assert.Contains("<Version>3.1.0</Version>", text);
		Assert.DoesNotContain("Version=\"", text);
	}

	[Fact]
	public void StillAddsAnUnrelatedPackageNextToConditionalPinsOfOtherPackages()
	{
		var path = Write(
			"<Project>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.Set(path, "Other", "1.1.0");
		CentralPackageVersionsFile.Set(path, "Brand.New", "5.0.0");

		var entries = CentralPackageVersionsFile.ReadEntries(path);
		Assert.Equal("1.1.0", Assert.Single(entries, e => e.Id == "Other").Version);
		Assert.Equal("5.0.0", Assert.Single(entries, e => e.Id == "Brand.New").Version);
		Assert.Equal("2.0.0", Assert.Single(entries, e => e.Id == "Serilog").Version);
	}

	[Fact]
	public void RefusesToAddAnUnconditionalEntryWhenThePackageHasConditionalPins()
	{
		var path = Write(
			"<Project>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n</Project>\n");
		var before = File.ReadAllText(path);

		Assert.Throws<InvalidOperationException>(() => CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0"));

		Assert.Equal(before, File.ReadAllText(path));
	}

	[Fact]
	public void UpdatesOnlyTheExplicitlySelectedConditionalPin()
	{
		var path = Write(
			"<Project>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net9.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"3.0.0\" />\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.SetConditional(path, "Serilog", "'$(TargetFramework)' == 'net9.0'", "3.1.0");

		Assert.Contains(("Serilog", "2.0.0", true), Versions(path));
		Assert.Contains(("Serilog", "3.1.0", true), Versions(path));
	}

	[Fact]
	public void RefusesToInventAnUnselectedConditionalPin()
	{
		var path = Write("<Project>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n</Project>\n");
		var before = File.ReadAllText(path);

		Assert.Throws<InvalidOperationException>(() => CentralPackageVersionsFile.SetConditional(path, "Serilog", "'$(TargetFramework)' == 'net9.0'", "3.1.0"));

		Assert.Equal(before, File.ReadAllText(path));
	}

	[Fact]
	public void RefusesToUpdateTheUnconditionalEntryWhenThePackageAlsoHasConditionalPins()
	{
		var path = Write(
			"<Project>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"2.5.0\" />\n  </ItemGroup>\n</Project>\n");

		var before = File.ReadAllText(path);

		Assert.Throws<InvalidOperationException>(() => CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0"));

		Assert.Equal(before, File.ReadAllText(path));
	}

	[Fact]
	public void HonoursAnUpdateAttribute()
	{
		var path = Write("<Project>\n  <ItemGroup>\n    <PackageVersion Update=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0");

		Assert.Equal(("Serilog", "3.1.0", false), Assert.Single(Versions(path)));
	}

	[Fact]
	public void KeepsCrLfLineEndingsAndAByteOrderMark()
	{
		var path = Path.Combine(directory, "Directory.Packages.props");
		var text = "<Project>\r\n  <ItemGroup>\r\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n";
		File.WriteAllBytes(path, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
			.Concat(System.Text.Encoding.UTF8.GetBytes(text)).ToArray());

		CentralPackageVersionsFile.Set(path, "Other", "1.0.0");

		var bytes = File.ReadAllBytes(path);
		Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
		var result = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
		Assert.Equal(
			"<Project>\r\n  <ItemGroup>\r\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\r\n    <PackageVersion Include=\"Other\" Version=\"1.0.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n",
			result);
	}

	[Fact]
	public void KeepsAnExistingXmlDeclaration()
	{
		var path = Write("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n  </ItemGroup>\n</Project>\n");

		CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0");

		Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", File.ReadAllText(path));
	}

	[Fact]
	public void ReadsTheUnconditionalVersionsIgnoringCase()
	{
		var path = Write(
			"<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"3.1.0\" />\n    <PackageVersion Update=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\n    <PackageVersion Include=\"Serilog\" Version=\"2.0.0\" />\n    <PackageVersion Include=\"OnlyNet8\" Version=\"9.0.0\" />\n  </ItemGroup>\n</Project>\n");

		var versions = CentralPackageVersionsFile.Read(path);

		Assert.Equal("3.1.0", versions["serilog"]);
		Assert.Equal("1.0.0", versions["Other"]);
		Assert.False(versions.ContainsKey("OnlyNet8"));
	}

	[Fact]
	public void RejectsAMalformedFileWithoutWritingIt()
	{
		var path = Write("<Project><ItemGroup></Project>");
		var before = File.ReadAllText(path);

		Assert.ThrowsAny<Exception>(() => CentralPackageVersionsFile.Set(path, "Serilog", "3.1.0"));

		Assert.Equal(before, File.ReadAllText(path));
	}
}
