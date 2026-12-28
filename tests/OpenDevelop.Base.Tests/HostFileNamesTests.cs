using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A form's files are renamed while it is open in the Windows Forms designer.</summary>
public class HostFileNamesTests
{
	readonly HostFileNames<object> names = new();
	readonly object form = new(), other = new();

	[Fact]
	public void AnAnswerWithTheOldNameFindsTheFile()
	{
		Assert.Equal("/a/Form1.cs", names.Give(form, "/a/Form1.cs"));
		Assert.Same(form, names.Find("/a/form1.cs"));

		// The host is given the documents again, and answers to an earlier request after that.
		names.Give(form, "/a/Main.cs");
		Assert.Same(form, names.Find("/a/Main.cs"));
		Assert.Same(form, names.Find("/a/Form1.cs"));
	}

	[Fact]
	public void ANameBelongsToTheFileThatHadItLast()
	{
		names.Give(form, "/a/Form1.cs");
		names.Give(form, "/a/Main.cs");
		names.Give(other, "/a/Form1.cs");
		Assert.Same(other, names.Find("/a/Form1.cs"));
		Assert.Same(form, names.Find("/a/Main.cs"));
		Assert.Null(names.Find("/a/Else.cs"));
		Assert.Null(names.Find(null));
	}
}
