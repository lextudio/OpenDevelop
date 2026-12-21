using System.Net;
using System.Reflection;
using System.Text;
using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SymbolStoreTests : IDisposable
{
	static readonly string Module = typeof(Enumerable).Assembly.Location;
	const string SourceLink = """{"documents":{"/_/*":"https://example.org/all/*","/_/src/Linq/*":"https://example.org/linq/*"}}""";

	readonly string root = Directory.CreateTempSubdirectory("od-symbols-").FullName;
	readonly (byte[] Pdb, string ServerPath) symbols = SyntheticPdb.Create(Module, "/_/src/Linq/Select.cs", 12, SourceLink);

	public void Dispose() => Directory.Delete(root, recursive: true);

	sealed class FakeServer(Func<Uri, byte[]?> answer) : HttpMessageHandler
	{
		public readonly List<Uri> Asked = [];
		public string? Checksum;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Asked.Add(request.RequestUri!);
			Checksum = request.Headers.TryGetValues("SymbolChecksum", out var values) ? values.Single() : null;
			return Task.FromResult(answer(request.RequestUri!) is { } bytes ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
				: new HttpResponseMessage(HttpStatusCode.NotFound));
		}
	}

	string Cache => Path.Combine(root, "cache");

	string Write(string path, byte[] content)
	{
		string file = Path.Combine(root, path);
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllBytes(file, content);
		return file;
	}

	[Fact]
	public async Task AServerIsAskedOnce_InOrder_WithTheChecksumOfTheModule()
	{
		var server = new FakeServer(uri => uri.Host == "second" ? symbols.Pdb : null);
		var store = new SymbolStore(Cache, new HttpClient(server));
		string[] servers = ["https://first/symbols/", "not an address", "https://second/symbols"];

		string found = await store.FindAsync(Module, [], servers);
		Assert.Equal(symbols.Pdb, File.ReadAllBytes(found));
		Assert.Equal(["https://first/symbols/" + symbols.ServerPath, "https://second/symbols/" + symbols.ServerPath], server.Asked.Select(u => u.ToString()));
		Assert.Matches("^SHA256:[0-9a-f]{64}$", server.Checksum);

		Assert.Equal(found, await store.FindAsync(Module, [], servers));
		Assert.Equal(2, server.Asked.Count);
		Assert.Single(Directory.GetFiles(Cache, "*", SearchOption.AllDirectories));
	}

	[Fact]
	public async Task AFolderComesBeforeTheServers_AsAPlainFileOrLaidOutAsAServer()
	{
		var server = new FakeServer(_ => throw new InvalidOperationException("no request"));
		var store = new SymbolStore(Cache, new HttpClient(server));
		string plain = Write("plain/System.Linq.pdb", symbols.Pdb), laidOut = Write("store/" + symbols.ServerPath, symbols.Pdb);

		Assert.Equal(Path.GetFullPath(plain), Path.GetFullPath(await store.FindAsync(Module, [Path.Combine(root, "missing"), Path.Combine(root, "plain")], ["https://first"])));
		Assert.Equal(Path.GetFullPath(laidOut), Path.GetFullPath(await store.FindAsync(Module, [Path.Combine(root, "store")], ["https://first"])));
	}

	[Fact]
	public async Task APdbOfAnotherBuild_OrNoPdb_IsNotUsed()
	{
		byte[] other = SyntheticPdb.Create(Module, "/_/Select.cs", 1, "{}", wrongId: true).Pdb;
		Write("folder/System.Linq.pdb", other);
		foreach (byte[] answer in new[] { other, Encoding.UTF8.GetBytes("<html>Sign in</html>") }) {
			var store = new SymbolStore(Cache, new HttpClient(new FakeServer(_ => answer)));
			Assert.Null(await store.FindAsync(Module, [Path.Combine(root, "folder")], ["https://first"]));
			Assert.False(Directory.Exists(Cache) && Directory.EnumerateFiles(Cache, "*", SearchOption.AllDirectories).Any());
		}
	}

	[Fact]
	public async Task WithoutServers_NothingIsAsked_AndAServerThatFailsIsNoError()
	{
		var server = new FakeServer(_ => throw new HttpRequestException("offline"));
		var store = new SymbolStore(Cache, new HttpClient(server));
		Assert.Null(await store.FindAsync(Module, [], []));
		Assert.Empty(server.Asked);
		Assert.Null(await store.FindAsync(Module, [], ["https://first"]));
		Assert.Single(server.Asked);
		Assert.Null(await store.FindAsync(Path.Combine(root, "missing.dll"), [], ["https://first"]));
	}

	[Fact]
	public void SourceLink_IsReadFromThePdb_AndTheMostSpecificPatternCounts()
	{
		string pdb = Write("a.pdb", symbols.Pdb);
		Assert.Equal("https://example.org/linq/Select.cs", SymbolStore.GetSourceLinkUrl(pdb, "/_/src/Linq/Select.cs"));
		Assert.Equal("https://example.org/all/src/C%23/A.cs", SymbolStore.GetSourceLinkUrl(pdb, "/_/src/C#/A.cs"));
		Assert.Null(SymbolStore.GetSourceLinkUrl(pdb, "/elsewhere/A.cs"));
		Assert.Null(SymbolStore.GetSourceLinkUrl(Path.Combine(root, "missing.pdb"), "/_/A.cs"));
	}
}
