using ICSharpCode.SharpDevelop.Designer.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class PendingPropertyValuesTests
{
	[Fact]
	public void TheLastValueCountsUntilItsEditHasLanded()
	{
		var values = new PendingPropertyValues<string>();
		string? Find(string element, string property) => values.Find(candidate => candidate == element, property);

		var size = values.Begin("ok", "Font", "Arial, 14.5, Regular");
		var bold = values.Begin("ok", "Font", "Arial, 14.5, Bold");
		Assert.Equal("Arial, 14.5, Bold", Find("ok", "Font"));
		Assert.Null(Find("ok", "Padding"));
		Assert.Null(Find("cancel", "Font"));

		// The first edit has landed; the row built for it must still show the second.
		size.Dispose();
		Assert.Equal("Arial, 14.5, Bold", Find("ok", "Font"));

		bold.Dispose();
		bold.Dispose();
		Assert.Null(Find("ok", "Font"));
	}

	[Fact]
	public void ANewSessionForgetsAnEditThatIsNeverAnswered()
	{
		var values = new PendingPropertyValues<string>();
		var lost = values.Begin("ok", "Font", "Arial, 20, Regular");
		values.Clear();
		Assert.Null(values.Find(candidate => candidate == "ok", "Font"));

		values.Begin("ok", "Font", "Arial, 9, Regular");
		// The lost edit may still fail later; that does not touch the new one.
		lost.Dispose();
		Assert.Equal("Arial, 9, Regular", values.Find(candidate => candidate == "ok", "Font"));
	}

	[Fact]
	public void ARefusedEditLeavesTheOneBeforeIt()
	{
		var values = new PendingPropertyValues<string>();
		values.Begin("ok", "Padding", "8, 4, 8, 4");
		values.Begin("ok", "Padding", "x").Dispose();
		Assert.Equal("8, 4, 8, 4", values.Find(candidate => candidate == "ok", "Padding"));
	}
}
