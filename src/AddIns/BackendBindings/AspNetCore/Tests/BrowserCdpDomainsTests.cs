using System;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using static AspNetCore.Tests.CdpWire;

namespace AspNetCore.Tests;

public sealed class BrowserCdpDomainsTests
{
	[Fact]
	public void RequiresClient()
	{
		Assert.Throws<ArgumentNullException>(() => new ICSharpCode.AspNetCore.BrowserCdpDomains(null));
	}

	[Fact]
	public async Task ValidatesNavigationAndBreakpointArguments()
	{
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		var domains = new ICSharpCode.AspNetCore.BrowserCdpDomains(client);
		await Assert.ThrowsAsync<ArgumentException>(() => domains.NavigateAsync(""));
		await Assert.ThrowsAsync<ArgumentException>(() => domains.SetBreakpointByUrlAsync("", 0));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => domains.SetBreakpointByUrlAsync("app.js", -1));
	}

	[Fact]
	public async Task SendsExpectedMethodsAndOmitsAnAbsentColumnNumber()
	{
		var requests = new JsonElement[3];
		using var server = new WebSocketServer(async socket => {
			for (var i = 0; i < requests.Length; i++) {
				requests[i] = await ReceiveRequestAsync(socket);
				await SendTextAsync(socket, $"{{\"id\":{requests[i].GetProperty("id").GetInt32()},\"result\":{{}}}}");
			}
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await client.ConnectAsync(server.Endpoint, TestContext.Current.CancellationToken);
		var domains = new ICSharpCode.AspNetCore.BrowserCdpDomains(client);
		await domains.NavigateAsync("https://localhost:5001/").WaitAsync(TimeSpan.FromSeconds(10));
		await domains.SetBreakpointByUrlAsync("app.js", 3).WaitAsync(TimeSpan.FromSeconds(10));
		await domains.SetBreakpointByUrlAsync("app.js", 4, 7).WaitAsync(TimeSpan.FromSeconds(10));
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Equal("Page.navigate", requests[0].GetProperty("method").GetString());
		Assert.Equal("https://localhost:5001/", requests[0].GetProperty("params").GetProperty("url").GetString());
		Assert.Equal("Debugger.setBreakpointByUrl", requests[1].GetProperty("method").GetString());
		Assert.Equal(3, requests[1].GetProperty("params").GetProperty("lineNumber").GetInt32());
		Assert.False(requests[1].GetProperty("params").TryGetProperty("columnNumber", out _));
		Assert.Equal(7, requests[2].GetProperty("params").GetProperty("columnNumber").GetInt32());
	}
}
