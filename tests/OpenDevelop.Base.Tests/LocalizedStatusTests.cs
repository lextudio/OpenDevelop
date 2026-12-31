using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The status line of a designer after the language of the IDE was changed.</summary>
public class LocalizedStatusTests
{
	[Fact]
	public void ThePresentTextIsWrittenAgain_ButNotOverAnotherOne()
	{
		var (line, language) = ("", "English");
		var status = new LocalizedStatus(() => line, text => line = text);
		void Change(string to)
		{
			language = to;
			status.ReceiveWeakEvent(typeof(object), this, EventArgs.Empty);
		}
		Change("German");
		Assert.Equal("", line);

		status.Show(() => "Starting, " + language);
		status.Show(() => "Rendered, " + language);
		Assert.Equal("Rendered, German", line);
		Change("French");
		Assert.Equal("Rendered, French", line);

		line = "An error";
		Change("English");
		Assert.Equal("An error", line);
	}
}
