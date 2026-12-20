using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SourceLinkCacheTests : IDisposable
{
	readonly string root = Path.Combine(Path.GetTempPath(), "od-sourcelink-" + Guid.NewGuid().ToString("N"));

	public void Dispose()
	{
		if (!Directory.Exists(root))
			return;
		foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
			File.SetAttributes(file, FileAttributes.Normal);
		Directory.Delete(root, recursive: true);
	}

	sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
	{
		public int Requests;
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref Requests);
			return Task.FromResult(answer(request));
		}
	}

	const string Url = "https://raw.githubusercontent.com/owner/repo/abc123/src/Lib/Widget.cs";
	const string BuildPath = "/_/src/Lib/Widget.cs";

	[Fact]
	public async Task Downloads_Once_KeepsTheFileName_AndMakesItReadOnly()
	{
		var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("class Widget {}") });
		var cache = new SourceLinkCache(root, new HttpClient(handler));

		string first = await cache.GetFileAsync(Url, BuildPath);
		string second = await cache.GetFileAsync(Url, BuildPath);

		Assert.NotNull(first);
		Assert.Equal(first, second);
		Assert.Equal("Widget.cs", Path.GetFileName(first));
		Assert.StartsWith(root, first);
		Assert.Equal("class Widget {}", File.ReadAllText(first));
		Assert.True(File.GetAttributes(first).HasFlag(FileAttributes.ReadOnly));
		Assert.Equal(1, handler.Requests);
	}

	[Fact]
	public void EmbeddedText_IsStoredOncePerText_ReadOnly_UnderTheOriginalName()
	{
		var cache = new SourceLinkCache(root, new HttpClient(new FakeHandler(_ => throw new InvalidOperationException("no download"))));

		string first = cache.StoreText("class Widget {}", BuildPath);
		string again = cache.StoreText("class Widget {}", BuildPath);
		string changed = cache.StoreText("class Widget { int x; }", BuildPath);

		Assert.NotNull(first);
		Assert.Equal(first, again);
		Assert.NotEqual(first, changed);
		Assert.Equal("Widget.cs", Path.GetFileName(first));
		Assert.StartsWith(root, first);
		Assert.Equal("class Widget {}", File.ReadAllText(first));
		Assert.True(File.GetAttributes(first).HasFlag(FileAttributes.ReadOnly));
		Assert.Null(cache.StoreText(null, BuildPath));
	}

	[Fact]
	public async Task AFailedDownload_ReturnsNull_AndIsTriedAgain()
	{
		var status = HttpStatusCode.NotFound;
		var handler = new FakeHandler(_ => new HttpResponseMessage(status) { Content = new StringContent("ok") });
		var cache = new SourceLinkCache(root, new HttpClient(handler));

		Assert.Null(await cache.GetFileAsync(Url, BuildPath));
		status = HttpStatusCode.OK;
		Assert.NotNull(await cache.GetFileAsync(Url, BuildPath));
		Assert.Equal(2, handler.Requests);
	}

	[Theory]
	[InlineData("file:///etc/passwd")]
	[InlineData("not a url")]
	[InlineData("")]
	public async Task OnlyHttpUrls_AreFetched(string url)
	{
		var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
		var cache = new SourceLinkCache(root, new HttpClient(handler));

		Assert.Null(await cache.GetFileAsync(url, BuildPath));
		Assert.Equal(0, handler.Requests);
	}

	[Fact]
	public void DifferentUrls_ForTheSameName_DoNotCollide()
	{
		var cache = new SourceLinkCache(root, new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));
		Assert.NotEqual(cache.GetLocalPath(Url, BuildPath), cache.GetLocalPath(Url.Replace("abc123", "def456"), BuildPath));
		Assert.Equal("Widget.cs", Path.GetFileName(cache.GetLocalPath(Url, @"C:\build\src\Lib\Widget.cs")));
	}
}
