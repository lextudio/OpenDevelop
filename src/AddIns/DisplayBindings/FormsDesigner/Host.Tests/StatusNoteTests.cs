using ICSharpCode.FormsDesigner.OutOfProcess;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

public sealed class StatusNoteTests
{
	[Fact]
	public void ANote_GoesAway_UnlessAnotherMessageHasTakenItsPlace()
	{
		var bar = "Ready";
		var note = new StatusNote(() => bar, message => bar = message ?? "Ready");
		note.Show("imageList1 has no default event.");
		Assert.Equal("imageList1 has no default event.", bar);
		note.Clear();
		Assert.Equal("Ready", bar);

		note.Show("imageList1 has no default event.");
		bar = "Build finished";
		note.Clear();
		Assert.Equal("Build finished", bar);

		// It has forgotten its message, also when the same text comes from someone else.
		bar = "imageList1 has no default event.";
		note.Clear();
		Assert.Equal("imageList1 has no default event.", bar);
	}
}
