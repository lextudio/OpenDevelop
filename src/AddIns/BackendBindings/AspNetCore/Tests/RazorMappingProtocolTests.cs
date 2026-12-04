using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorMappingProtocolTests
{
	[Fact]
	public void RejectsStaleSourceSnapshot()
	{
		var request = new RazorMappingRequest("file:///workspace/App.slnx", "file:///workspace/Pages/Index.razor", 4, "sha256:one", "hover");
		Assert.True(RazorMappingProtocol.IsCurrent(request, request.Document, 4, "sha256:one"));
		Assert.False(RazorMappingProtocol.IsCurrent(request, request.Document, 5, "sha256:one"));
		Assert.False(RazorMappingProtocol.IsCurrent(request, request.Document, 4, "sha256:two"));
	}
}
