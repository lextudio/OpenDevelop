using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.XamlBinding;
using Nerdbank.Streams;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The .xaml language server proxy routes each document to its runtime's server: these drive it as the IDE's LSP client
/// would, with in-memory servers.
/// </summary>
public class XamlLanguageServerProxyTests
{
	static CancellationToken Ct => TestContext.Current.CancellationToken;
	static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

	/// <summary>Content-Length framed messages over one stream.</summary>
	sealed class Peer(Stream stream)
	{
		readonly SemaphoreSlim writeLock = new(1, 1);

		public async Task<JsonObject> ReadAsync()
		{
			int length = -1;
			var line = new StringBuilder();
			var one = new byte[1];
			while (true) {
				if (await stream.ReadAsync(one, Ct).AsTask().WaitAsync(Wait, Ct) == 0)
					throw new EndOfStreamException();
				if (one[0] == '\n') {
					string header = line.ToString().TrimEnd('\r');
					line.Clear();
					if (header.Length == 0)
						break;
					if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
						length = int.Parse(header.Substring(15).Trim(), CultureInfo.InvariantCulture);
				} else {
					line.Append((char)one[0]);
				}
			}
			var body = new byte[length];
			await stream.ReadExactlyAsync(body, Ct).AsTask().WaitAsync(Wait, Ct);
			return JsonNode.Parse(body)!.AsObject();
		}

		/// <summary>The next message with <paramref name="method"/>, skipping others.</summary>
		public async Task<JsonObject> ReadAsync(string method)
		{
			while (true) {
				JsonObject message = await ReadAsync();
				if ((string?)message["method"] == method)
					return message;
			}
		}

		/// <summary>The next answer (a message without a method).</summary>
		public async Task<JsonObject> ReadAnswerAsync()
		{
			while (true) {
				JsonObject message = await ReadAsync();
				if (message["method"] == null)
					return message;
			}
		}

		public async Task WriteAsync(JsonObject message)
		{
			message["jsonrpc"] = "2.0";
			byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
			await writeLock.WaitAsync(Ct);
			try {
				await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), Ct);
				await stream.WriteAsync(body, Ct);
				await stream.FlushAsync(Ct);
			} finally {
				writeLock.Release();
			}
		}
	}

	sealed class Harness : IAsyncDisposable
	{
		public readonly Peer Client;
		public readonly ConcurrentQueue<(XamlServerLaunch Launch, Peer Server, Stream Stream)> Started = new();
		readonly SemaphoreSlim startedSignal = new(0);
		readonly Stream clientStream;
		readonly Task proxy;
		/// <summary>Tells the proxy that more files may have a server.</summary>
		public Action Changed = () => { };
		/// <summary>Tells the proxy that project files have changed.</summary>
		public Action<IReadOnlyCollection<string>> ProjectsChanged = _ => { };

		public Harness(Func<string, XamlServerLaunch?> resolve, Func<string, string?>? unavailable = null)
		{
			var (client, server) = FullDuplexStream.CreatePair();
			clientStream = client;
			Client = new Peer(client);
			proxy = XamlLanguageServerProxy.RunAsync(server, server, resolve, launch => {
				var (proxySide, serverSide) = FullDuplexStream.CreatePair();
				Started.Enqueue((launch, new Peer(serverSide), serverSide));
				startedSignal.Release();
				return new XamlServerConnection(proxySide, proxySide, proxySide);
			}, _ => { }, CancellationToken.None, unavailable, retry => {
				Changed = retry;
				return new SemaphoreSlim(0);
			}, changed => {
				ProjectsChanged = changed;
				return new SemaphoreSlim(0);
			});
		}

		/// <summary>The next server started, after its handshake: it answers initialize with <paramref name="legend"/>.</summary>
		public async Task<(XamlServerLaunch Launch, Peer Server, Stream Stream, JsonObject Initialize)> NextServerAsync(params string[] legend)
		{
			Assert.True(await startedSignal.WaitAsync(Wait, Ct), "no server started");
			Assert.True(Started.TryDequeue(out var started));
			JsonObject initialize = await started.Server.ReadAsync("initialize");
			await started.Server.WriteAsync(new JsonObject {
				["id"] = initialize["id"]!.DeepClone(),
				["result"] = new JsonObject { ["capabilities"] = new JsonObject { ["semanticTokensProvider"] = new JsonObject {
					["legend"] = new JsonObject { ["tokenTypes"] = new JsonArray(legend.Select(t => (JsonNode?)t).ToArray()), ["tokenModifiers"] = new JsonArray() },
				} } },
			});
			await started.Server.ReadAsync("initialized");
			return (started.Launch, started.Server, started.Stream, initialize);
		}

		public async Task<JsonObject> InitializeAsync(params string[] tokenTypes)
		{
			await Client.WriteAsync(new JsonObject {
				["id"] = 1, ["method"] = "initialize",
				["params"] = new JsonObject {
					["rootUri"] = "file:///work/",
					["capabilities"] = new JsonObject { ["textDocument"] = new JsonObject { ["semanticTokens"] = new JsonObject {
						["tokenTypes"] = new JsonArray(tokenTypes.Select(t => (JsonNode?)t).ToArray()),
					} } },
				},
			});
			JsonObject answer = await Client.ReadAnswerAsync();
			await Client.WriteAsync(new JsonObject { ["method"] = "initialized", ["params"] = new JsonObject() });
			return answer;
		}

		public Task OpenAsync(string uri, string text) => Client.WriteAsync(new JsonObject {
			["method"] = "textDocument/didOpen",
			["params"] = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "xaml", ["version"] = 1, ["text"] = text } },
		});

		public Task RequestAsync(int id, string method, string uri) => Client.WriteAsync(new JsonObject {
			["id"] = id, ["method"] = method,
			["params"] = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri }, ["position"] = new JsonObject { ["line"] = 0, ["character"] = 1 } },
		});

		public async ValueTask DisposeAsync()
		{
			clientStream.Dispose();
			await proxy.WaitAsync(Wait, Ct);
		}
	}

	static string Uri(string name) => new Uri(Path.Combine(Path.GetTempPath(), name)).AbsoluteUri;

	static XamlServerLaunch? ByName(string path) => Path.GetFileName(path) switch {
		var n when n.StartsWith("wpf", StringComparison.Ordinal) => new XamlServerLaunch("wpf", "dotnet", null, new[] { "exec", "wpf-ls.dll" }),
		var n when n.StartsWith("uno", StringComparison.Ordinal) => new XamlServerLaunch("uno", "dotnet", null, new[] { "exec", "uno-ls.dll" }),
		_ => null,
	};

	[Fact]
	public async Task AFileOfAMissingAddInGetsAnErrorAndNoServer()
	{
		await using var harness = new Harness(ByName, path => Path.GetFileName(path).StartsWith("winui", StringComparison.Ordinal) ? "not installed" : null);
		await harness.InitializeAsync("type");
		string winui = Uri("winui-page.xaml");

		await harness.OpenAsync(winui, "<Page/>");
		JsonObject published = await harness.Client.ReadAsync("textDocument/publishDiagnostics");

		Assert.Equal(winui, (string?)published["params"]!["uri"]);
		Assert.Equal("not installed", (string?)published["params"]!["diagnostics"]![0]!["message"]);
		Assert.Equal(1, (int)published["params"]!["diagnostics"]![0]!["severity"]!);
		Assert.Empty(harness.Started);

		await harness.Client.WriteAsync(new JsonObject {
			["method"] = "textDocument/didClose",
			["params"] = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = winui } },
		});
		JsonObject cleared = await harness.Client.ReadAsync("textDocument/publishDiagnostics");
		Assert.Empty(cleared["params"]!["diagnostics"]!.AsArray());
	}

	[Fact]
	public async Task AFileOpenedBeforeItsSolution_IsOpenedInItsServerLater()
	{
		bool solutionOpen = false;
		await using var harness = new Harness(path => solutionOpen ? ByName(path) : null, _ => solutionOpen ? null : "no solution");
		await harness.InitializeAsync("type");
		string first = Uri("wpf-first.xaml"), second = Uri("wpf-second.xaml");
		await harness.OpenAsync(first, "<Window/>");
		JsonObject published = await harness.Client.ReadAsync("textDocument/publishDiagnostics");
		Assert.Equal("no solution", (string?)published["params"]!["diagnostics"]![0]!["message"]);
		await harness.Client.WriteAsync(new JsonObject {
			["method"] = "textDocument/didChange",
			["params"] = new JsonObject {
				["textDocument"] = new JsonObject { ["uri"] = first, ["version"] = 2 },
				["contentChanges"] = new JsonArray(new JsonObject { ["text"] = "<Window />" }),
			},
		});
		// Its null answer shows that the change has been read.
		await harness.RequestAsync(7, "textDocument/hover", first);
		await harness.Client.ReadAnswerAsync();

		solutionOpen = true;
		harness.Changed();

		var server = await harness.NextServerAsync("type");
		JsonObject opened = await server.Server.ReadAsync("textDocument/didOpen");
		Assert.Equal(first, (string?)opened["params"]!["textDocument"]!["uri"]);
		Assert.Equal("<Window />", (string?)opened["params"]!["textDocument"]!["text"]);
		JsonObject cleared = await harness.Client.ReadAsync("textDocument/publishDiagnostics");
		Assert.Empty(cleared["params"]!["diagnostics"]!.AsArray());

		// Served documents are not opened again.
		harness.Changed();
		await harness.OpenAsync(second, "<Window/>");
		Assert.Equal(second, (string?)(await server.Server.ReadAsync("textDocument/didOpen"))["params"]!["textDocument"]!["uri"]);
		Assert.Empty(harness.Started);
	}

	/// <summary>The server reads a project once: without this it keeps the references of the moment the file was opened.</summary>
	[Fact]
	public async Task AProjectChangedByARestoreOrABuild_IsReadAgain_AndAnUnchangedOneIsNot()
	{
		string folder = Directory.CreateTempSubdirectory("xaml-inputs").FullName;
		try {
			string project = Path.Combine(folder, "App.csproj"), output = Path.Combine(folder, "App.dll");
			string assets = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "obj")).FullName, "project.assets.json");
			var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
			void Write(string file)
			{
				File.WriteAllText(file, "");
				File.SetLastWriteTimeUtc(file, time = time.AddMinutes(1));
			}
			var inputs = new XamlProjectInputs();
			IReadOnlyCollection<string> Look() => inputs.Changed(new[] { (project, (string?)output) });
			Write(project);
			Assert.Empty(Look());
			Assert.Empty(Look());
			Write(project);
			Assert.Equal(new[] { project }, Look());
			Write(assets);
			Assert.Equal(new[] { project }, Look());
			Write(output);
			Assert.Equal(new[] { project }, Look());
			Write(output);
			Assert.Empty(Look());

			await using var harness = new Harness(ByName);
			await harness.InitializeAsync("type");
			await harness.OpenAsync(Uri("wpf-window.xaml"), "<Window/>");
			var server = await harness.NextServerAsync("type");
			harness.ProjectsChanged(new[] { project });
			JsonNode change = (await server.Server.ReadAsync("workspace/didChangeWatchedFiles"))["params"]!["changes"]!.AsArray().Single()!;
			Assert.Equal(new Uri(project).AbsoluteUri, (string?)change["uri"]);
			Assert.Equal(2, (int?)change["type"]);
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task AServerThatStopsIsReportedOnItsDocuments()
	{
		await using var harness = new Harness(ByName);
		await harness.InitializeAsync("type");
		string wpf = Uri("wpf-page.xaml");
		await harness.OpenAsync(wpf, "<Window/>");
		var server = await harness.NextServerAsync("type");

		server.Stream.Dispose();

		JsonObject published = await harness.Client.ReadAsync("textDocument/publishDiagnostics");
		Assert.Equal(wpf, (string?)published["params"]!["uri"]);
		Assert.StartsWith("The XAML language server of this file stopped", (string?)published["params"]!["diagnostics"]![0]!["message"]);
	}

	[Fact]
	public async Task EachDocument_ReachesTheServerOfItsRuntime_UnderTheProxysOwnIds()
	{
		await using var harness = new Harness(ByName);
		JsonObject initialized = await harness.InitializeAsync("keyword", "type");
		Assert.Equal(1, (int)initialized["id"]!);
		Assert.Equal(1, (int)initialized["result"]!["capabilities"]!["textDocumentSync"]!["change"]!);

		string wpf = Uri("wpf-page.xaml"), uno = Uri("uno-page.xaml"), other = Uri("other.xaml");
		await harness.OpenAsync(wpf, "<Window/>");
		var wpfServer = await harness.NextServerAsync("type");
		Assert.Equal("wpf", wpfServer.Launch.Key);
		Assert.Equal("file:///work/", (string?)wpfServer.Initialize["params"]!["rootUri"]);
		JsonObject opened = await wpfServer.Server.ReadAsync("textDocument/didOpen");
		Assert.Equal(wpf, (string?)opened["params"]!["textDocument"]!["uri"]);
		Assert.Equal("<Window/>", (string?)opened["params"]!["textDocument"]!["text"]);

		await harness.OpenAsync(uno, "<Page/>");
		var unoServer = await harness.NextServerAsync();
		Assert.Equal("uno", unoServer.Launch.Key);
		Assert.Equal(uno, (string?)(await unoServer.Server.ReadAsync("textDocument/didOpen"))["params"]!["textDocument"]!["uri"]);

		// A hover for each document reaches its own server only, under an id of the proxy's; the answers come back under
		// the client's ids.
		await harness.RequestAsync(100, "textDocument/hover", uno);
		await harness.RequestAsync(101, "textDocument/hover", wpf);
		JsonObject unoHover = await unoServer.Server.ReadAsync("textDocument/hover");
		JsonObject wpfHover = await wpfServer.Server.ReadAsync("textDocument/hover");
		Assert.Equal(uno, (string?)unoHover["params"]!["textDocument"]!["uri"]);
		Assert.Equal(wpf, (string?)wpfHover["params"]!["textDocument"]!["uri"]);
		await wpfServer.Server.WriteAsync(new JsonObject { ["id"] = wpfHover["id"]!.DeepClone(), ["result"] = new JsonObject { ["contents"] = "wpf" } });
		await unoServer.Server.WriteAsync(new JsonObject { ["id"] = unoHover["id"]!.DeepClone(), ["result"] = new JsonObject { ["contents"] = "uno" } });
		var answers = new[] { await harness.Client.ReadAnswerAsync(), await harness.Client.ReadAnswerAsync() }.ToDictionary(a => (int)a["id"]!, a => (string?)a["result"]!["contents"]);
		Assert.Equal("uno", answers[100]);
		Assert.Equal("wpf", answers[101]);

		// A document no runtime serves gets null answers and starts nothing.
		await harness.OpenAsync(other, "<Foo/>");
		await harness.RequestAsync(102, "textDocument/hover", other);
		JsonObject none = await harness.Client.ReadAnswerAsync();
		Assert.Equal(102, (int)none["id"]!);
		Assert.Null(none["result"]);
		Assert.Empty(harness.Started);
	}

	[Fact]
	public async Task SemanticTokens_AreMappedOntoTheClientsTypes()
	{
		await using var harness = new Harness(ByName);
		await harness.InitializeAsync("type", "keyword");
		string wpf = Uri("wpf-tokens.xaml");
		await harness.OpenAsync(wpf, "<Window/>");
		var server = await harness.NextServerAsync("keyword", "unknown", "type");

		await harness.RequestAsync(7, "textDocument/semanticTokens/full", wpf);
		JsonObject request = await server.Server.ReadAsync("textDocument/semanticTokens/full");
		// keyword at (0,0), unknown at (0,4), type at (0,9), type at (2,1); modifiers are dropped.
		await server.Server.WriteAsync(new JsonObject { ["id"] = request["id"]!.DeepClone(), ["result"] = new JsonObject {
			["data"] = new JsonArray(0, 0, 3, 0, 1, 0, 4, 2, 1, 0, 0, 5, 4, 2, 3, 2, 1, 6, 2, 0),
		} });
		JsonObject answer = await harness.Client.ReadAnswerAsync();
		Assert.Equal(7, (int)answer["id"]!);
		Assert.Equal(new[] { 0, 0, 3, 1, 0, 0, 9, 4, 0, 0, 2, 1, 6, 0, 0 },
			answer["result"]!["data"]!.AsArray().Select(n => (int)n!).ToArray());
	}

	[Fact]
	public async Task AServersRequest_GoesToTheClient_AndItsAnswerBack()
	{
		await using var harness = new Harness(ByName);
		await harness.InitializeAsync();
		await harness.OpenAsync(Uri("wpf-config.xaml"), "<Window/>");
		var server = await harness.NextServerAsync();

		await server.Server.WriteAsync(new JsonObject { ["id"] = "server-1", ["method"] = "workspace/configuration", ["params"] = new JsonObject() });
		JsonObject forwarded = await harness.Client.ReadAsync("workspace/configuration");
		Assert.NotEqual("server-1", forwarded["id"]!.ToJsonString().Trim('"'));
		await harness.Client.WriteAsync(new JsonObject { ["id"] = forwarded["id"]!.DeepClone(), ["result"] = new JsonArray(1) });
		JsonObject answer = await server.Server.ReadAnswerAsync();
		Assert.Equal("server-1", (string?)answer["id"]);
		Assert.Equal(1, (int)answer["result"]![0]!);

		// Its notifications go to the client as they are.
		await server.Server.WriteAsync(new JsonObject { ["method"] = "textDocument/publishDiagnostics", ["params"] = new JsonObject { ["uri"] = "u" } });
		Assert.Equal("u", (string?)(await harness.Client.ReadAsync("textDocument/publishDiagnostics"))["params"]!["uri"]);
	}

	[Fact]
	public async Task AServerThatExits_FailsItsRequests_AndStartsAgainWithTheOpenDocuments()
	{
		await using var harness = new Harness(ByName);
		await harness.InitializeAsync();
		string wpf = Uri("wpf-crash.xaml");
		await harness.OpenAsync(wpf, "<Window/>");
		var first = await harness.NextServerAsync();
		await first.Server.ReadAsync("textDocument/didOpen");
		await harness.Client.WriteAsync(new JsonObject {
			["method"] = "textDocument/didChange",
			["params"] = new JsonObject {
				["textDocument"] = new JsonObject { ["uri"] = wpf, ["version"] = 2 },
				["contentChanges"] = new JsonArray(new JsonObject { ["text"] = "<Window Title=\"x\"/>" }),
			},
		});
		await first.Server.ReadAsync("textDocument/didChange");

		await harness.RequestAsync(20, "textDocument/hover", wpf);
		await first.Server.ReadAsync("textDocument/hover");
		first.Stream.Dispose();
		JsonObject failed = await harness.Client.ReadAnswerAsync();
		Assert.Equal(20, (int)failed["id"]!);
		Assert.NotNull(failed["error"]);

		await harness.RequestAsync(21, "textDocument/hover", wpf);
		var second = await harness.NextServerAsync();
		JsonObject reopened = await second.Server.ReadAsync("textDocument/didOpen");
		Assert.Equal("<Window Title=\"x\"/>", (string?)reopened["params"]!["textDocument"]!["text"]);
		Assert.Equal(2, (int)reopened["params"]!["textDocument"]!["version"]!);
		JsonObject hover = await second.Server.ReadAsync("textDocument/hover");
		await second.Server.WriteAsync(new JsonObject { ["id"] = hover["id"]!.DeepClone(), ["result"] = null });
		Assert.Equal(21, (int)(await harness.Client.ReadAnswerAsync())["id"]!);
	}

	[Fact]
	public async Task Cancellation_FollowsTheRequestToItsServer()
	{
		await using var harness = new Harness(ByName);
		await harness.InitializeAsync();
		string wpf = Uri("wpf-cancel.xaml");
		await harness.OpenAsync(wpf, "<Window/>");
		var server = await harness.NextServerAsync();
		await harness.RequestAsync(30, "textDocument/completion", wpf);
		JsonObject completion = await server.Server.ReadAsync("textDocument/completion");
		await harness.Client.WriteAsync(new JsonObject { ["method"] = "$/cancelRequest", ["params"] = new JsonObject { ["id"] = 30 } });
		JsonObject cancel = await server.Server.ReadAsync("$/cancelRequest");
		Assert.Equal(completion["id"]!.ToJsonString(), cancel["params"]!["id"]!.ToJsonString());
	}
}
