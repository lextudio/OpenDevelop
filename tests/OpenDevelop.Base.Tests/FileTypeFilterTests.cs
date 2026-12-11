using SearchAndReplace;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FileTypeFilterTests
{
	[Theory]
	[InlineData(null, "/a/LICENSE", true)]
	[InlineData("", "/a/LICENSE", true)]
	[InlineData(" ; ", "/a/b.cs", true)]
	[InlineData("*", "/a/LICENSE", true)]
	[InlineData("*.*", "/a/LICENSE", true)]
	[InlineData("*.cs", "/a/b.cs", true)]
	[InlineData("*.CS", "/a/b.cs", true)]
	[InlineData("*.cs", "/a/b.csproj", false)]
	[InlineData("*.cs", "/a.cs/b.xaml", false)]
	[InlineData("*.xaml; *.cs;", "/a/b.cs", true)]
	[InlineData("*.xaml; *.cs;", "/a/b.vb", false)]
	[InlineData("Wid*.cs", "/a/Widget.cs", true)]
	public void Matches_the_file_name(string filter, string fileName, bool expected)
	{
		Assert.Equal(expected, new FileTypeFilter(filter).Matches(fileName));
	}
}
