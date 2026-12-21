using Debugger.AddIn.Service;
using Xunit;

namespace OpenDevelop.Base.Tests;

// A value is marked when it differs from the one last seen at an earlier stop, however often it is read at this one.
public sealed class ValueHistoryTests
{
	[Fact]
	public void IsChanged_ComparesWithTheStopBefore()
	{
		var history = new ValueHistory();
		Assert.False(history.IsChanged("a", "1", 1));
		Assert.False(history.IsChanged("a", "1", 2));
		Assert.True(history.IsChanged("a", "2", 3));
		Assert.True(history.IsChanged("a", "2", 3));
		Assert.False(history.IsChanged("a", "2", 5));
		// Set by the user while stopped.
		Assert.True(history.IsChanged("a", "7", 5));
		Assert.False(history.IsChanged("b", "2", 5));
		history.Clear();
		Assert.False(history.IsChanged("a", "8", 6));
	}
}
