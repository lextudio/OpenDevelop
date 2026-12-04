using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace AspNetCore.Tests;

public sealed class HtmlLanguageServerProbeTests
{
	[Fact]
	public void RealHtmlServerCompletesLspHandshake()
	{
		var executable = Environment.GetEnvironmentVariable("OD_HTML_LSP_BIN");
		if (string.IsNullOrWhiteSpace(executable)) {
			var candidate = "/opt/homebrew/bin/vscode-html-language-server";
			executable = File.Exists(candidate) ? candidate : null;
		}
		Assert.SkipUnless(!string.IsNullOrWhiteSpace(executable) && File.Exists(executable), "vscode-html-language-server is not installed.");
		var info = new ProcessStartInfo(executable!) {
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = Path.GetTempPath()
		};
		info.ArgumentList.Add("--stdio");
		using var process = Process.Start(info)!;
		Send(process, 1, "initialize", new { processId = (int?)null, rootUri = "file:///tmp", capabilities = new { } });
		using var initialize = ReadResponse(process, 1);
		Assert.Equal(1, initialize.RootElement.GetProperty("id").GetInt32());
		Assert.True(initialize.RootElement.TryGetProperty("result", out _));
		SendNotification(process, "initialized", new { });
		var documentUri = "file:///tmp/OpenDevelopHtmlProbe.html";
		SendNotification(process, "textDocument/didOpen", new { textDocument = new { uri = documentUri, languageId = "html", version = 1, text = "<di" } });
		Send(process, 3, "textDocument/completion", new { textDocument = new { uri = documentUri }, position = new { line = 0, character = 3 } });
		using var completion = ReadResponse(process, 3);
		Assert.Equal(3, completion.RootElement.GetProperty("id").GetInt32());
		Assert.True(completion.RootElement.TryGetProperty("result", out _));
		Send(process, 4, "textDocument/formatting", new { textDocument = new { uri = documentUri }, options = new { tabSize = 2, insertSpaces = true } });
		using var formatting = ReadResponse(process, 4);
		Assert.Equal(4, formatting.RootElement.GetProperty("id").GetInt32());
		Assert.True(formatting.RootElement.TryGetProperty("result", out _));
		Send(process, 5, "textDocument/hover", new { textDocument = new { uri = documentUri }, position = new { line = 0, character = 1 } });
		using var hover = ReadResponse(process, 5);
		Assert.Equal(5, hover.RootElement.GetProperty("id").GetInt32());
		Assert.True(hover.RootElement.TryGetProperty("result", out _));
		Send(process, 6, "textDocument/documentSymbol", new { textDocument = new { uri = documentUri } });
		using var symbols = ReadResponse(process, 6);
		Assert.Equal(6, symbols.RootElement.GetProperty("id").GetInt32());
		Assert.True(symbols.RootElement.TryGetProperty("result", out _));
		Send(process, 2, "shutdown", null);
		using var shutdown = ReadResponse(process, 2);
		Assert.Equal(2, shutdown.RootElement.GetProperty("id").GetInt32());
		SendNotification(process, "exit", null);
		Assert.True(process.WaitForExit(10_000));
	}

	static void Send(Process process, int id, string method, object parameters)
		=> SendRaw(process, new { jsonrpc = "2.0", id, method, @params = parameters });

	static void SendNotification(Process process, string method, object parameters)
		=> SendRaw(process, new { jsonrpc = "2.0", method, @params = parameters });

	static void SendRaw(Process process, object message)
	{
		var body = JsonSerializer.SerializeToUtf8Bytes(message);
		var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
		process.StandardInput.BaseStream.Write(header);
		process.StandardInput.BaseStream.Write(body);
		process.StandardInput.BaseStream.Flush();
	}

	static JsonDocument ReadMessage(Process process)
	{
		var length = -1;
		string line;
		while ((line = ReadHeaderLine(process.StandardOutput.BaseStream)) != null && line.Length > 0)
			if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line[15..].Trim());
		Assert.True(length >= 0, "The HTML language server did not send a Content-Length header.");
		var bytes = new byte[length];
		for (var offset = 0; offset < length;) offset += process.StandardOutput.BaseStream.Read(bytes, offset, length - offset);
		return JsonDocument.Parse(bytes);
	}

	static JsonDocument ReadResponse(Process process, int id)
	{
		while (true) {
			var message = ReadMessage(process);
			if (message.RootElement.TryGetProperty("id", out var value) && value.GetInt32() == id)
				return message;
			message.Dispose();
		}
	}

	static string ReadHeaderLine(Stream stream)
	{
		var builder = new StringBuilder();
		while (true) {
			var value = stream.ReadByte();
			if (value < 0) return builder.Length == 0 ? null : builder.ToString();
			if (value == '\n') return builder.ToString().TrimEnd('\r');
			builder.Append((char)value);
		}
	}
}
