#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;

namespace ICSharpCode.Translations;

/// <summary>
/// One LSP session over a stream. The questions are answered by <see cref="PoAnalyzer"/> (pure, tested without the IDE); this
/// class only converts between LSP positions (0-based line and UTF-16 character) and offsets, holds the open documents
/// (full text sync), publishes diagnostics, and resolves a <c>#:</c> reference to the file it names (relative to the
/// project folder, the parent of the <c>po</c> folder, else to the .po's own folder).
/// </summary>
public sealed class PoLanguageServer
{
	readonly ConcurrentDictionary<string, string> documents = new(StringComparer.Ordinal);
	JsonRpc rpc = null!;

	public static JsonRpc Start(Stream stream)
	{
		var server = new PoLanguageServer();
		var rpc = new JsonRpc(new HeaderDelimitedMessageHandler(stream, stream, new SystemTextJsonFormatter()));
		server.rpc = rpc;
		void Request(string method, Func<JsonElement, object?> handler)
			=> rpc.AddLocalRpcMethod(handler.Method, handler.Target, new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true });
		void Notification(string method, Action<JsonElement> handler)
			=> rpc.AddLocalRpcMethod(handler.Method, handler.Target, new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true });
		Request("initialize", _ => new {
			capabilities = new {
				textDocumentSync = 1, // full
				completionProvider = new { }, // the editor triggers on the file type's CompletionTriggerCharacters
				hoverProvider = true,
				definitionProvider = true,
				documentSymbolProvider = true,
			},
			serverInfo = new { name = "OpenDevelop gettext" },
		});
		Notification("initialized", _ => { });
		Request("shutdown", _ => null);
		Notification("exit", _ => rpc.Dispose());
		Notification("textDocument/didOpen", p => server.Set(p.GetProperty("textDocument").GetProperty("uri").GetString()!, p.GetProperty("textDocument").GetProperty("text").GetString() ?? ""));
		Notification("textDocument/didChange", p => {
			var changes = p.GetProperty("contentChanges");
			if (changes.GetArrayLength() > 0)
				server.Set(p.GetProperty("textDocument").GetProperty("uri").GetString()!, changes[changes.GetArrayLength() - 1].GetProperty("text").GetString() ?? "");
		});
		Notification("textDocument/didClose", p => server.documents.TryRemove(p.GetProperty("textDocument").GetProperty("uri").GetString()!, out _));
		Notification("textDocument/didSave", _ => { });
		Notification("workspace/didChangeConfiguration", _ => { });
		Request("textDocument/completion", server.Complete);
		Request("textDocument/hover", server.Hover);
		Request("textDocument/definition", server.Definition);
		Request("textDocument/documentSymbol", server.Symbols);
		rpc.StartListening();
		return rpc;
	}

	void Set(string uri, string text)
	{
		documents[uri] = text;
		var lines = Lines(text);
		var diagnostics = PoAnalyzer.Analyze(text).Select(problem => new {
			range = LineRange(lines, problem.Line),
			severity = problem.Severity switch { PoSeverity.Error => 1, PoSeverity.Warning => 2, _ => 3 },
			code = problem.Id,
			source = "gettext",
			message = problem.Message,
		}).ToArray();
		_ = rpc.NotifyWithParameterObjectAsync("textDocument/publishDiagnostics", new { uri, diagnostics });
	}

	bool TryGet(JsonElement parameters, out string uri, out string text, out int offset)
	{
		uri = parameters.GetProperty("textDocument").GetProperty("uri").GetString()!;
		offset = 0;
		if (!documents.TryGetValue(uri, out text!)) return false;
		if (parameters.TryGetProperty("position", out var position))
			offset = OffsetOf(text, position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32());
		return true;
	}

	object? Complete(JsonElement parameters)
	{
		if (!TryGet(parameters, out _, out var text, out var offset) || PoAnalyzer.Complete(text, offset) is not { } result)
			return Array.Empty<object>();
		var range = new { start = PositionOf(text, Math.Min(result.Start, offset)), end = PositionOf(text, offset) };
		return result.Items.Select(item => new {
			label = item.Display,
			detail = item.Description,
			textEdit = new { range, newText = item.Insertion },
		}).ToArray();
	}

	object? Hover(JsonElement parameters)
	{
		if (!TryGet(parameters, out _, out var text, out var offset)) return null;
		var line = PositionOf(text, offset).line + 1;
		return PoAnalyzer.Hover(text, line) is { } hover ? new { contents = new { kind = "markdown", value = hover } } : null;
	}

	object? Definition(JsonElement parameters)
	{
		if (!TryGet(parameters, out var uri, out var text, out var offset) || PoAnalyzer.ReferenceAt(text, offset) is not { } reference
			|| !Uri.TryCreate(uri, UriKind.Absolute, out var po) || !po.IsFile)
			return Array.Empty<object>();
		var poDirectory = Path.GetDirectoryName(po.LocalPath) ?? "";
		var roots = new List<string>();
		if (string.Equals(Path.GetFileName(poDirectory), "po", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(poDirectory) is { } project) roots.Add(project);
		roots.Add(poDirectory);
		foreach (var root in roots) {
			var candidate = Path.GetFullPath(Path.Combine(root, reference.Path.Replace('/', Path.DirectorySeparatorChar)));
			if (File.Exists(candidate)) {
				var at = new { line = Math.Max(1, reference.Line) - 1, character = 0 };
				return new[] { new { uri = new Uri(candidate).AbsoluteUri, range = new { start = at, end = at } } };
			}
		}
		return Array.Empty<object>();
	}

	object? Symbols(JsonElement parameters)
	{
		if (!TryGet(parameters, out _, out var text, out _)) return Array.Empty<object>();
		var lines = Lines(text);
		return PoAnalyzer.Outline(text).Select(item => {
			var range = LineRange(lines, item.Line);
			// The entry's state (header, translated, fuzzy, untranslated) is its detail.
			return new { name = item.Name, detail = item.Kind, kind = item.Kind == "header" ? 19 /* Object; a Module would be flattened as a container */ : 15 /* String */, range, selectionRange = range };
		}).ToArray();
	}

	static string[] Lines(string text) => text.Replace("\r", "").Split('\n');

	static object LineRange(string[] lines, int line)
	{
		var length = line - 1 < lines.Length ? lines[line - 1].Length : 0;
		return new { start = new { line = line - 1, character = 0 }, end = new { line = line - 1, character = length } };
	}

	internal static int OffsetOf(string text, int line, int character)
	{
		var currentLine = 0;
		var offset = 0;
		while (offset < text.Length && currentLine < line) {
			if (text[offset] == '\n') currentLine++;
			offset++;
		}
		return Math.Min(text.Length, offset + character);
	}

	internal static (int line, int character) PositionOf(string text, int offset)
	{
		offset = Math.Max(0, Math.Min(offset, text.Length));
		var line = 0;
		var lineStart = 0;
		for (var index = 0; index < offset; index++)
			if (text[index] == '\n') { line++; lineStart = index + 1; }
		return (line, offset - lineStart);
	}
}
