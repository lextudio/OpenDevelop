using System.Net;
using System.Net.Sockets;
using ICSharpCode.AspNetCore;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The wait before the browser opens must not run the code of the page: a breakpoint there stopped at the IDE's own requests.</summary>
public sealed class UrlReadinessTests
{
	static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task WaitSendsNoRequest_AndEndsWhileThePageDoesNotAnswer()
	{
		using var server = new TcpListener(IPAddress.Loopback, 0);
		server.Start();
		// The server accepts and never answers, as one whose page stands at a breakpoint.
		await UrlReadiness.WaitAsync("http://localhost:" + ((IPEndPoint)server.LocalEndpoint).Port + "/", Token);
		using var visitor = await server.AcceptTcpClientAsync(Token);
		Assert.Equal(0, await visitor.GetStream().ReadAsync(new byte[1], Token));
		Assert.False(server.Pending());
	}

	[Fact]
	public async Task WaitHasNoLimitWhileTheProgramIsDebugged()
	{
		using var port = new TcpListener(IPAddress.Loopback, 0);
		port.Start();
		int number = ((IPEndPoint)port.LocalEndpoint).Port;
		port.Stop();
		var wait = UrlReadiness.WaitAsync("http://127.0.0.1:" + number + "/", Token, () => true, TimeSpan.Zero);
		await Task.Delay(500, Token);
		Assert.False(wait.IsCompleted);
		using var server = new TcpListener(IPAddress.Loopback, number);
		server.Start();
		await wait.WaitAsync(TimeSpan.FromSeconds(10), Token);
	}

	[Fact]
	public async Task WaitEndsWithTheProgram()
	{
		using var port = new TcpListener(IPAddress.Loopback, 0);
		port.Start();
		string url = "http://127.0.0.1:" + ((IPEndPoint)port.LocalEndpoint).Port + "/";
		port.Stop();
		int asked = 0;
		await Assert.ThrowsAsync<InvalidOperationException>(() => UrlReadiness.WaitAsync(url, Token, () => asked++ == 0));
		await Assert.ThrowsAsync<InvalidOperationException>(() => UrlReadiness.WaitAsync(url, Token, timeout: TimeSpan.Zero));
	}

	[Fact]
	public async Task TheProgramsOwnWordsCount_NotAnotherProgramAtThePort()
	{
		using var other = new TcpListener(IPAddress.Loopback, 0);
		other.Start();
		string url = "http://localhost:" + ((IPEndPoint)other.LocalEndpoint).Port + "/page";
		var listening = new ListeningAddresses();
		var wait = UrlReadiness.WaitAsync(url, Token, () => true, listening: listening);
		await Task.Delay(2500, Token);
		Assert.False(wait.IsCompleted);
		listening.Read("\e[32minfo\e[39m: Microsoft.Hosting.Lifetime[14]\r\n      Now listening on: http://[::]:50");
		listening.Read("99\r\n");
		Assert.Equal("http://localhost:5099/page", await wait.WaitAsync(TimeSpan.FromSeconds(10), Token));
	}

	[Fact]
	public async Task ThePortCountsWhenTheProgramSaysNothing()
	{
		using var server = new TcpListener(IPAddress.Loopback, 0);
		server.Start();
		int number = ((IPEndPoint)server.LocalEndpoint).Port;
		server.Stop();
		string url = "http://127.0.0.1:" + number + "/";
		var wait = UrlReadiness.WaitAsync(url, Token, () => true, listening: new ListeningAddresses());
		await Task.Delay(500, Token);
		using var late = new TcpListener(IPAddress.Loopback, number);
		late.Start();
		Assert.Equal(url, await wait.WaitAsync(TimeSpan.FromSeconds(10), Token));
	}

	[Fact]
	public async Task ThePageIsRequestedOnceWhenAskedFor_AndTheWaitLastsUntilItAnswers()
	{
		using var server = new TcpListener(IPAddress.Loopback, 0);
		server.Start();
		string url = "http://localhost:" + ((IPEndPoint)server.LocalEndpoint).Port + "/start";
		var listening = new ListeningAddresses();
		listening.Read("Now listening on: " + new Uri(url).GetLeftPart(UriPartial.Authority) + "\n");
		var wait = UrlReadiness.WaitAsync(url, Token, () => true, TimeSpan.Zero, listening, requestPage: true);
		using var visitor = await server.AcceptTcpClientAsync(Token);
		using var reader = new StreamReader(visitor.GetStream());
		Assert.Equal("GET /start HTTP/1.1", await reader.ReadLineAsync(Token));
		// The page stands at a breakpoint.
		await Task.Delay(1500, Token);
		Assert.False(wait.IsCompleted);
		Assert.False(server.Pending());
		await visitor.GetStream().WriteAsync("HTTP/1.1 500 Error\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), Token);
		Assert.Equal(url, await wait.WaitAsync(TimeSpan.FromSeconds(10), Token));
	}

	[Theory]
	[InlineData("Now listening on: https://localhost:7001\nNow listening on: http://localhost:5000\n", "http://localhost:5000/a")]
	[InlineData("{\"Message\":\"Now listening on: http://localhost:5000\",\"State\":{}}", "http://localhost:5000/a")]
	[InlineData("Now listening on: \e[36m\"http://localhost:5000\"\e[0m", "http://localhost:5000/a")]
	[InlineData("Now listening on: http://localhost:5000", null)]
	[InlineData("Now listening on: http://unix:/tmp/web.sock\n", null)]
	public void AddressesAreReadFromTheOutput(string output, string? page)
	{
		var listening = new ListeningAddresses();
		listening.Read(output);
		Assert.Equal(page, listening.Find("http://localhost:5000/a"));
	}
}
