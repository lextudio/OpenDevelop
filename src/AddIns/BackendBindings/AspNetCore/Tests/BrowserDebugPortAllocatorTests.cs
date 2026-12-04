using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BrowserDebugPortAllocatorTests
{
	[Fact]
	public void ReturnsValidEphemeralPort()
	{
		var port = BrowserDebugPortAllocator.FindFreePort();
		Assert.InRange(port, 1, 65535);
	}
}
