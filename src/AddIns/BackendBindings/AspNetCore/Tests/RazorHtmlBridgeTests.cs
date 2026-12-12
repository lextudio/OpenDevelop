using System.Text.Json;
using System.Collections.Generic;
using ICSharpCode.AspNetCore.AddIn;
using ICSharpCode.AspNetCore;
using Xunit;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using System.IO;

namespace AspNetCore.Tests;

public sealed class RazorHtmlBridgeTests
{
	sealed class RecordingHtmlService : RazorHtmlBridge.IHtmlLanguageService
	{
		public string? Method;
		public JsonElement? Response { get; set; }
		public Func<Task<JsonElement?>>? ResponseFactory { get; set; }
		public async Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text, string method, JsonElement parameters, CancellationToken cancellationToken)
		{
			Method = method;
			return ResponseFactory != null ? await ResponseFactory() : Response;
		}
		public Task CloseDocumentAsync(string fileName) => Task.CompletedTask;
	}

	sealed class LspHtmlService : RazorHtmlBridge.IHtmlLanguageService
	{
		readonly LspLanguageService service;
		public LspHtmlService(LspLanguageService service) => this.service = service;
		public Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text, string method, JsonElement parameters, CancellationToken cancellationToken)
			=> service.RequestDocumentAsync(documentId, text, method, parameters, cancellationToken);
		public Task CloseDocumentAsync(string fileName) => service.CloseDocumentAsync(fileName);
	}

	[Fact]
	public async Task RealHtmlLanguageServerCanServeAProjectedRazorRequest()
	{
		var executable = Environment.GetEnvironmentVariable("OD_HTML_LSP_BIN") ?? "/opt/homebrew/bin/vscode-html-language-server";
		Assert.SkipUnless(File.Exists(executable), "vscode-html-language-server is not installed.");
		var workspace = Path.Combine(Path.GetTempPath(), "OpenDevelop-RazorHtml-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workspace);
		var service = new LspLanguageService(new LspServerLaunchSpec("html", executable, workspace, "--stdio"), new Uri(workspace + Path.DirectorySeparatorChar).AbsoluteUri);
		try {
			var bridge = new RazorHtmlBridge(_ => new LspHtmlService(service));
			var handlers = bridge.CreateHandlers();
			await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
				textDocument = new { uri = "file:///Users/test/Real.razor" }, checksum = "real",
				text = "<!--generated--><div></div>", sourceText = "<div></div>",
				projectionMap = new[] { new { sourceStart = 0, generatedStart = 15, length = 11 } }
			}), CancellationToken.None);

			await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
				textDocument = new { uri = "file:///Users/test/Real.razor" }, checksum = "completion",
				text = "<!--generated--><di", sourceText = "<di",
				projectionMap = new[] { new { sourceStart = 0, generatedStart = 15, length = 3 } }
			}), CancellationToken.None);
			var completion = await handlers["textDocument/completion"](JsonSerializer.SerializeToElement(new {
				textDocument = new { uri = "file:///Users/test/Real.razor" }, checksum = "completion",
				request = new { textDocument = new { uri = "file:///Users/test/Real.razor" }, position = new { line = 0, character = 3 } }
			}), CancellationToken.None);

			Assert.True(completion.HasValue);
			Assert.True(completion.Value.TryGetProperty("items", out var items));
			Assert.Equal(JsonValueKind.Array, items.ValueKind);
		} finally {
			await service.DisposeAsync();
			try { Directory.Delete(workspace, true); } catch { }
		}
	}

	[Fact]
	public async Task RequestsAreForwardedToInjectedHtmlServiceAndMappedBack()
	{
		var service = new RecordingHtmlService {
			Response = JsonSerializer.SerializeToElement(new {
				contents = "html",
				range = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } }
			})
		};
		var bridge = new RazorHtmlBridge(_ => service);
		var handlers = bridge.CreateHandlers();
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Injected.razor" }, checksum = "one",
			text = "<!--generated--><p>Hello</p>", sourceText = "<p>Hello</p>",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 15, length = 12 } }
		}), CancellationToken.None);

		var response = await handlers["textDocument/hover"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Injected.razor" }, checksum = "one",
			request = new { textDocument = new { uri = "file:///Users/test/Injected.razor" } }
		}), CancellationToken.None);

		Assert.Equal("textDocument/hover", service.Method);
		Assert.Equal(3, response!.Value.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
		Assert.Equal(8, response.Value.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
	}

	/// <summary>What the Razor server really sends: the HTML alone, with the C# masked in place, so positions need no mapping.</summary>
	[Fact]
	public async Task HtmlPublishedWithoutSourceTextKeepsTheAnswersPositions()
	{
		const string uri = "file:///Users/test/Counter.razor";
		var range = new { start = new { line = 0, character = 1 }, end = new { line = 0, character = 3 } };
		var service = new RecordingHtmlService { Response = JsonSerializer.SerializeToElement(new {
			isIncomplete = false, items = new[] { new { label = "h1", textEdit = new { range, newText = "h1" } } }
		}) };
		var handlers = new RazorHtmlBridge(_ => service).CreateHandlers();
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri }, checksum = "one", text = "<h1>/*~~~*/</h1>"
		}), CancellationToken.None);

		var request = new { textDocument = new { uri }, checksum = "one", request = new { textDocument = new { uri }, position = range.end } };
		var completion = await handlers["textDocument/completion"](JsonSerializer.SerializeToElement(request), CancellationToken.None);
		var item = completion!.Value.GetProperty("items")[0];
		Assert.Equal("h1", item.GetProperty("label").GetString());
		Assert.Equal(1, item.GetProperty("textEdit").GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());

		// A location in the projection names the Razor file.
		service.Response = JsonSerializer.SerializeToElement(new[] { new { uri = uri + ".__razor.html", range } });
		var definition = await handlers["textDocument/definition"](JsonSerializer.SerializeToElement(request), CancellationToken.None);
		Assert.Equal(uri, definition!.Value[0].GetProperty("uri").GetString());
	}

	[Fact]
	public async Task MaplessProjectionRejectsRangeResponse()
	{
		var service = new RecordingHtmlService { Response = JsonSerializer.SerializeToElement(new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } } }) };
		var bridge = new RazorHtmlBridge(_ => service);
		var handlers = bridge.CreateHandlers();
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/NoMap.razor" }, checksum = "one", text = "<p>", sourceText = "<p>"
		}), CancellationToken.None);
		var response = await handlers["textDocument/hover"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/NoMap.razor" }, checksum = "one", request = new { textDocument = new { uri = "file:///Users/test/NoMap.razor" } }
		}), CancellationToken.None);
		Assert.True(response.HasValue);
		Assert.Equal(JsonValueKind.Null, response.Value.ValueKind);
	}

	[Fact]
	public void MapsLocationLinkTargetRanges()
	{
		var map = new RazorProjectionMap(new[] { new RazorProjectionSegment(0, 10, 4) });
		var response = JsonSerializer.SerializeToElement(new[] { new { targetUri = "file:///Page.razor.__razor.html", targetRange = new { start = new { line = 0, character = 10 }, end = new { line = 0, character = 14 } }, targetSelectionRange = new { start = new { line = 0, character = 11 }, end = new { line = 0, character = 13 } } } });
		var mapped = RazorHtmlResponseMapper.MapResult(response, "file:///Page.razor.__razor.html", "file:///Page.razor", "0123456789abcd", "abcd", map);
		Assert.Equal(0, mapped[0].GetProperty("targetRange").GetProperty("start").GetProperty("character").GetInt32());
		Assert.Equal(1, mapped[0].GetProperty("targetSelectionRange").GetProperty("start").GetProperty("character").GetInt32());
	}

	[Fact]
	public void PublishDiagnosticsGoToTheRazorDiagnosticsSink()
	{
		var bridge = new RazorHtmlBridge(_ => new RecordingHtmlService());
		string resolved = null;
		JsonElement? published = null;
		bridge.SetRazorDiagnosticsSink((uri, diagnostics) => { resolved = uri; published = diagnostics; });
		bridge.TryUpdateForTest(JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///tmp/A.razor" }, checksum = "1", text = "<!--generated-->x", sourceText = "x", projectionMap = new[] { new { sourceStart = 0, generatedStart = 16, length = 1 } } }));
		var notification = JsonSerializer.SerializeToElement(new { uri = "file:///tmp/A.razor.__razor.html", diagnostics = new[] { new { range = new { start = new { line = 0, character = 16 }, end = new { line = 0, character = 17 } }, message = "html" } } });
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](notification);
		Assert.Equal("file:///tmp/A.razor", resolved);
		Assert.Equal("html", published!.Value.GetProperty("diagnostics")[0].GetProperty("message").GetString());
		// A newer projection clears them.
		bridge.TryUpdateForTest(JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///tmp/A.razor" }, checksum = "2", text = "<!--generated-->y", sourceText = "y", projectionMap = new[] { new { sourceStart = 0, generatedStart = 16, length = 1 } } }));
		Assert.Null(published);
		bridge.Dispose();
	}

	[Fact]
	public void HtmlServerNotificationsReachTheBridgeAsJson()
	{
		var sourceUri = "file:///Users/test/Notified.razor";
		var bridge = CreateBridgeWithProjection(new RecordingHtmlService(), sourceUri);
		bridge.OnHtmlServerNotification("textDocument/publishDiagnostics", JsonSerializer.Serialize(new {
			uri = sourceUri + ".__razor.html",
			diagnostics = new[] { new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } }, message = "html" } }
		}));
		Assert.True(bridge.TryGetDiagnostics(sourceUri, out _));
		bridge.Dispose();
	}
	[Fact]
	public async Task CloseHandlerIgnoresNonFileUri()
	{
		var handlers = new RazorHtmlBridge().CreateHandlers();
		var close = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "https://example.test/Page.razor" } });
		var result = await handlers["razor/closeHtml"](close, CancellationToken.None);
		Assert.NotNull(result);
	}
	[Fact]
	public async Task UpdateAndCloseHandlersUseTheProjectionStore()
	{
		var bridge = new RazorHtmlBridge();
		var handlers = bridge.CreateHandlers();
		var update = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", text = "<p>Hello</p>" });
		var accepted = await handlers["razor/updateHtml"](update, CancellationToken.None);
		Assert.True(accepted!.Value.GetProperty("accepted").GetBoolean());
		var close = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" } });
		await handlers["razor/closeHtml"](close, CancellationToken.None);
		var stale = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", request = new { } });
		Assert.Null(await handlers["textDocument/hover"](stale, CancellationToken.None));
	}

	[Fact]
	public void DiagnosticsNotificationStoresThePhysicalDocumentEnvelope()
	{
		var bridge = new RazorHtmlBridge();
		var notifications = bridge.CreateNotificationHandlers();
		var publish = JsonSerializer.SerializeToElement(new {
			uri = "file:///Users/test/Page.razor.__razor.html",
			diagnostics = Array.Empty<object>()
		});

		notifications["textDocument/publishDiagnostics"](publish);

		Assert.False(bridge.TryGetDiagnostics("file:///Users/test/Page.razor", out _));
	}

	[Fact]
	public void DiagnosticsWithoutAProjectionSnapshotAreDropped()
	{
		var bridge = new RazorHtmlBridge();
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](JsonSerializer.SerializeToElement(new {
			uri = "file:///Users/test/Missing.razor.__razor.html",
			diagnostics = new[] { new { range = new { start = new { line = 0, character = 99 }, end = new { line = 0, character = 100 } }, message = "generated" } }
		}));

		Assert.False(bridge.TryGetDiagnostics("file:///Users/test/Missing.razor", out _));
	}

	[Fact]
	public async Task DiagnosticPullReturnsCachedProjectionDiagnostics()
	{
		var bridge = new RazorHtmlBridge();
		var handlers = bridge.CreateHandlers();
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", text = "<p />", sourceText = "<p />",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 0, length = 5 } }
		}), CancellationToken.None);
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](
			JsonSerializer.SerializeToElement(new {
				uri = "file:///Users/test/Page.razor.__razor.html",
				diagnostics = new[] { new { message = "markup error" } }
			}));

		var request = JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one",
			request = new { textDocument = new { uri = "file:///Users/test/Page.razor" } }
		});
		JsonElement? response = await handlers["textDocument/diagnostic"](request, CancellationToken.None);

		Assert.True(response.HasValue);
		Assert.Equal("full", response.Value.GetProperty("kind").GetString());
		Assert.Equal("markup error", response.Value.GetProperty("items")[0].GetProperty("message").GetString());
	}

	[Fact]
	public async Task NewProjectionChecksumClearsPreviousPullDiagnostics()
	{
		var bridge = new RazorHtmlBridge();
		var handlers = bridge.CreateHandlers();
		var update = new { textDocument = new { uri = "file:///Users/test/Changed.razor" }, checksum = "one", text = "<p />", sourceText = "<p />", projectionMap = new[] { new { sourceStart = 0, generatedStart = 0, length = 5 } } };
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(update), CancellationToken.None);
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](JsonSerializer.SerializeToElement(new { uri = "file:///Users/test/Changed.razor.__razor.html", diagnostics = new[] { new { message = "old" } } }));
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Changed.razor" }, checksum = "two", text = "<div />", sourceText = "<div />", projectionMap = new[] { new { sourceStart = 0, generatedStart = 0, length = 6 } } }), CancellationToken.None);

		var request = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Changed.razor" }, checksum = "two", request = new { textDocument = new { uri = "file:///Users/test/Changed.razor" } } });
		Assert.Null(await handlers["textDocument/diagnostic"](request, CancellationToken.None));
	}

	[Fact]
	public async Task CloseHandlerClearsCachedDiagnostics()
	{
		var bridge = new RazorHtmlBridge();
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](
			JsonSerializer.SerializeToElement(new { uri = "file:///Users/test/Page.razor.__razor.html", diagnostics = Array.Empty<object>() }));
		var close = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" } });

		await bridge.CreateHandlers()["razor/closeHtml"](close, CancellationToken.None);

		Assert.False(bridge.TryGetDiagnostics("file:///Users/test/Page.razor", out _));
	}

	[Fact]
	public async Task UpdateHandlerStoresOptionalProjectionSegments()
	{
		var bridge = new RazorHtmlBridge();
		var update = JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", text = "<p />",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 0, length = 3 } }
		});

		var result = await bridge.CreateHandlers()["razor/updateHtml"](update, CancellationToken.None);

		Assert.True(result!.Value.GetProperty("accepted").GetBoolean());
	}

	[Fact]
	public async Task DiagnosticsRangeMapsToSourceWhenSnapshotAndSegmentsMatch()
	{
		var bridge = new RazorHtmlBridge();
		var handlers = bridge.CreateHandlers();
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", text = "<p>Hello</p>", sourceText = "<p>Hello</p>",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 0, length = 12 } }
		}), CancellationToken.None);
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](JsonSerializer.SerializeToElement(new {
			uri = "file:///Users/test/Page.razor.__razor.html",
			diagnostics = new[] { new { range = new { start = new { line = 0, character = 3 }, end = new { line = 0, character = 8 } }, message = "markup error" } }
		}));

		Assert.True(bridge.TryGetDiagnostics("file:///Users/test/Page.razor", out var stored));
		Assert.Equal(3, stored.GetProperty("diagnostics")[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
		Assert.Equal(8, stored.GetProperty("diagnostics")[0].GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
	}

	[Fact]
	public async Task DiagnosticsRangeMapsGeneratedOffsetBackToSource()
	{
		var bridge = new RazorHtmlBridge();
		var handlers = bridge.CreateHandlers();
		await handlers["razor/updateHtml"](JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = "file:///Users/test/Offset.razor" }, checksum = "offset",
			text = "<!--generated--><p>Hello</p>", sourceText = "<p>Hello</p>",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 15, length = 12 } }
		}), CancellationToken.None);
		bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](JsonSerializer.SerializeToElement(new {
			uri = "file:///Users/test/Offset.razor.__razor.html",
			diagnostics = new[] { new { range = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } }, message = "markup error" } }
		}));

		Assert.True(bridge.TryGetDiagnostics("file:///Users/test/Offset.razor", out var stored));
		Assert.Equal(3, stored.GetProperty("diagnostics")[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
		Assert.Equal(8, stored.GetProperty("diagnostics")[0].GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
	}

	[Fact]
	public async Task RenameMapsWorkspaceEditOnceThroughTheRequestRouter()
	{
		var sourceUri = "file:///Users/test/Page.razor";
		var projectionUri = "file:///Users/test/Page.razor.__razor.html";
		var alternateProjectionKey = "FILE:///users/test/page.razor.__razor.html";
		var service = new RecordingHtmlService { Response = JsonSerializer.SerializeToElement(new {
			changes = new Dictionary<string, object?> { [alternateProjectionKey] = new[] { new { range = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } }, newText = "World" } } },
			documentChanges = new[] { new { textDocument = new { uri = projectionUri, version = 1 }, edits = new[] { new { range = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } }, newText = "World" } } } }
		}) };
		var bridge = CreateBridgeWithProjection(service, sourceUri);
		var response = await bridge.CreateHandlers()["textDocument/rename"](CreateProjectionRequest(sourceUri), CancellationToken.None);
		Assert.Equal("textDocument/rename", service.Method);
		Assert.Equal(3, response!.Value.GetProperty("changes").GetProperty(sourceUri)[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
		Assert.False(response.Value.GetProperty("changes").TryGetProperty(alternateProjectionKey, out _));
		var documentEdit = response.Value.GetProperty("documentChanges")[0];
		Assert.Equal(sourceUri, documentEdit.GetProperty("textDocument").GetProperty("uri").GetString());
		Assert.Equal(3, documentEdit.GetProperty("edits")[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
	}

	[Fact]
	public async Task CodeActionMapsNestedWorkspaceEditThroughTheRequestRouter()
	{
		var sourceUri = "file:///Users/test/CodeAction.razor";
		var projectionUri = sourceUri + ".__razor.html";
		var service = new RecordingHtmlService { Response = JsonSerializer.SerializeToElement(new[] { new {
			title = "Replace text", edit = new { changes = new Dictionary<string, object?> { [projectionUri] = new[] { new { range = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } }, newText = "World" } } } }
		} }) };
		var bridge = CreateBridgeWithProjection(service, sourceUri);
		var response = await bridge.CreateHandlers()["textDocument/codeAction"](CreateProjectionRequest(sourceUri), CancellationToken.None);
		var edit = response!.Value[0].GetProperty("edit").GetProperty("changes");
		Assert.Equal(3, edit.GetProperty(sourceUri)[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
		Assert.False(edit.TryGetProperty(projectionUri, out _));
	}

	[Fact]
	public async Task CompletionMapsCompletionListDefaultEditRange()
	{
		var sourceUri = "file:///Users/test/Completion.razor";
		var service = new RecordingHtmlService { Response = JsonSerializer.SerializeToElement(new {
			items = new[] { new { label = "Hello", textEdit = new { newText = "Hello", insert = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 18 } }, replace = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } } } } },
			itemDefaults = new { editRange = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } } }
		}) };
		var bridge = CreateBridgeWithProjection(service, sourceUri);
		var response = await bridge.CreateHandlers()["textDocument/completion"](CreateProjectionRequest(sourceUri), CancellationToken.None);
		var range = response!.Value.GetProperty("itemDefaults").GetProperty("editRange");
		Assert.Equal(3, range.GetProperty("start").GetProperty("character").GetInt32());
		Assert.Equal(8, range.GetProperty("end").GetProperty("character").GetInt32());
		var textEdit = response.Value.GetProperty("items")[0].GetProperty("textEdit");
		Assert.Equal(3, textEdit.GetProperty("insert").GetProperty("start").GetProperty("character").GetInt32());
		Assert.Equal(8, textEdit.GetProperty("replace").GetProperty("end").GetProperty("character").GetInt32());
	}

	[Fact]
	public async Task InFlightRenameIsRejectedAfterProjectionChanges()
	{
		var sourceUri = "file:///Users/test/Concurrent.razor";
		var projectionUri = sourceUri + ".__razor.html";
		var responseReady = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var service = new RecordingHtmlService { ResponseFactory = async () => { requestStarted.TrySetResult(); return await responseReady.Task; } };
		var bridge = CreateBridgeWithProjection(service, sourceUri);
		var request = bridge.CreateHandlers()["textDocument/rename"](CreateProjectionRequest(sourceUri), CancellationToken.None);
		await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.True(bridge.TryUpdateForTest(JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = sourceUri }, checksum = "newer", text = "<!--other--><p>New</p>", sourceText = "<p>New</p>",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 14, length = 10 } }
		})));
		responseReady.SetResult(JsonSerializer.SerializeToElement(new {
			changes = new Dictionary<string, object?> { [projectionUri] = new[] { new { range = new { start = new { line = 0, character = 18 }, end = new { line = 0, character = 23 } }, newText = "Old" } } }
		}));
		var result = await request;
		Assert.True(result.HasValue);
		Assert.Equal(JsonValueKind.Null, result.Value.ValueKind);
	}

	[Fact]
	public void MalformedDiagnosticsNotificationDoesNotThrow()
	{
		var sourceUri = "file:///Users/test/Malformed.razor";
		var bridge = CreateBridgeWithProjection(new RecordingHtmlService(), sourceUri);
		var notification = JsonSerializer.SerializeToElement(new { uri = sourceUri + ".__razor.html" });
		var exception = Record.Exception(() => bridge.CreateNotificationHandlers()["textDocument/publishDiagnostics"](notification));
		Assert.Null(exception);
	}

	static RazorHtmlBridge CreateBridgeWithProjection(RecordingHtmlService service, string sourceUri)
	{
		var bridge = new RazorHtmlBridge(_ => service);
		bridge.TryUpdateForTest(JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = sourceUri }, checksum = "request-test", text = "<!--generated--><p>Hello</p>", sourceText = "<p>Hello</p>",
			projectionMap = new[] { new { sourceStart = 0, generatedStart = 15, length = 12 } }
		}));
		return bridge;
	}

	static JsonElement CreateProjectionRequest(string sourceUri) => JsonSerializer.SerializeToElement(new {
		textDocument = new { uri = sourceUri }, checksum = "request-test",
		request = new { textDocument = new { uri = sourceUri }, position = new { line = 0, character = 3 } }
	});

	[Fact]
	public void ResponseRangesInOtherFilesKeepTheirOriginalCoordinates()
	{
		var map = new RazorProjectionMap(new[] { new RazorProjectionSegment(0, 10, 4) });
		var response = JsonSerializer.SerializeToElement(new[] { new { uri = "file:///other.cs", range = new { start = new { line = 0, character = 10 }, end = new { line = 0, character = 12 } } } });
		var mapped = RazorHtmlResponseMapper.MapResult(response, "file:///Page.razor.__razor.html", "file:///Page.razor", "0123456789abcd", "abcd", map);
		Assert.Equal(10, mapped[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
	}

	[Fact]
	public async Task UpdateWithFractionalProjectionRangeIsRejectedWithoutThrowing()
	{
		var bridge = new RazorHtmlBridge(_ => new RecordingHtmlService());
		var update = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///tmp/BadMap.razor" }, checksum = "1", text = "x", sourceText = "x", projectionMap = new[] { new { sourceStart = 0.5, generatedStart = 0, length = 1 } } });
		var result = await bridge.CreateHandlers()["razor/updateHtml"](update, CancellationToken.None);
		Assert.Equal(false, result!.Value.GetProperty("accepted").GetBoolean());
	}

	[Fact]
	public void ResponseRangeAcrossSegmentsIsRejected()
	{
		var map = new RazorProjectionMap(new[] {
			new RazorProjectionSegment(0, 0, 3),
			new RazorProjectionSegment(5, 3, 3)
		});
		var response = JsonSerializer.SerializeToElement(new { range = new { start = new { line = 0, character = 2 }, end = new { line = 0, character = 4 } } });

		var mapped = RazorHtmlResponseMapper.MapResult(response, "file:///Page.razor.__razor.html", "file:///Page.razor", "abcdef", "12345678", map);
		Assert.Equal(JsonValueKind.Null, mapped.ValueKind);
	}
}
