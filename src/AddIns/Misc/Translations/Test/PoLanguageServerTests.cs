using System.Text.Json;
using ICSharpCode.Translations;
using Nerdbank.Streams;
using StreamJsonRpc;
using Xunit;

namespace Translations.Tests;

/// <summary>The gettext language server, driven over LSP as the IDE's client drives it.</summary>
public sealed class PoLanguageServerTests
{
	const string Header = "msgid \"\"\nmsgstr \"\"\n\"Language: fr\\n\"\n\"Content-Type: text/plain; charset=UTF-8\\n\"\n\"Plural-Forms: nplurals=2; plural=(n > 1);\\n\"\n\n";

	[Fact]
	public async Task Session_PublishesDiagnosticsAndAnswersOutlineHoverAndCompletion()
	{
		var ct = TestContext.Current.CancellationToken;
		var (clientStream, serverStream) = FullDuplexStream.CreatePair();
		using var server = PoLanguageServer.Start(serverStream);
		var published = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		using var client = new JsonRpc(new HeaderDelimitedMessageHandler(clientStream, clientStream, new SystemTextJsonFormatter()));
		var onPublished = new Action<JsonElement>(p => published.TrySetResult(p.Clone()));
		client.AddLocalRpcMethod(onPublished.Method, onPublished.Target,
			new JsonRpcMethodAttribute("textDocument/publishDiagnostics") { UseSingleObjectParameterDeserialization = true });
		client.StartListening();

		var initialized = await client.InvokeWithParameterObjectAsync<JsonElement>("initialize", new { processId = 1, rootUri = (string?)null, capabilities = new { } }, ct);
		Assert.True(initialized.GetProperty("capabilities").GetProperty("documentSymbolProvider").GetBoolean());

		const string uri = "file:///tmp/po/fr.po";
		var text = Header + "msgid \"%s has %d files\"\nmsgstr \"%s a des fichiers\"\n";
		await client.NotifyWithParameterObjectAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "po", version = 1, text } });
		var diagnostics = await published.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
		var problem = Assert.Single(diagnostics.GetProperty("diagnostics").EnumerateArray());
		Assert.Equal("PO1001", problem.GetProperty("code").GetString());
		Assert.Equal(1, problem.GetProperty("severity").GetInt32());
		var msgstrLine = text.Split('\n').ToList().FindIndex(l => l.StartsWith("msgstr \"%s a des", StringComparison.Ordinal));
		Assert.Equal(msgstrLine, problem.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()); // 0-based

		var symbols = await client.InvokeWithParameterObjectAsync<JsonElement>("textDocument/documentSymbol", new { textDocument = new { uri } }, ct);
		Assert.Equal(new[] { "Header", "%s has %d files" }, symbols.EnumerateArray().Select(s => s.GetProperty("name").GetString()).ToArray());
		Assert.Equal("translated", symbols[1].GetProperty("detail").GetString());

		var hover = await client.InvokeWithParameterObjectAsync<JsonElement>("textDocument/hover", new { textDocument = new { uri }, position = new { line = msgstrLine, character = 3 } }, ct);
		Assert.Equal(PoAnalyzer.Hover(text, msgstrLine + 1), hover.ValueKind == JsonValueKind.Null ? null : hover.GetProperty("contents").GetProperty("value").GetString());

		// Completion answers with what the analyzer offers there (an empty list where it offers nothing).
		var line = msgstrLine;
		var completion = await client.InvokeWithParameterObjectAsync<JsonElement>("textDocument/completion", new { textDocument = new { uri }, position = new { line, character = 8 } }, ct);
		var offset = PoLanguageServer.OffsetOf(text, line, 8);
		var expected = PoAnalyzer.Complete(text, offset)?.Items.Select(i => i.Display).ToArray() ?? Array.Empty<string>();
		Assert.Equal(expected, completion.EnumerateArray().Select(c => c.GetProperty("label").GetString()).ToArray());
	}

	[Fact]
	public void Positions_RoundTripOffsets()
	{
		const string text = "ab\ncde\n\nf";
		for (var offset = 0; offset <= text.Length; offset++) {
			var (line, character) = PoLanguageServer.PositionOf(text, offset);
			Assert.Equal(offset, PoLanguageServer.OffsetOf(text, line, character));
		}
	}
}
