using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

/// <summary>
/// The R0 exit gate of doc/technotes/razor-blazor-ide.md: the deployed Razor language-server payload is launched through
/// <see cref="RazorLanguageServerPayload.CreateStartInfo"/> (the real launch contract) and answers semantic requests for a
/// <c>.razor</c> document of a real project. It needs the payload deployed by the AspNetCore build (RoslynLanguageServerVersion
/// set) for the host RID, the selected SDK host (DOTNET_HOST_PATH, set by Microsoft.Testing.Platform) and a restore that
/// reaches the Microsoft.AspNetCore.App targeting pack; when any of that is missing the test is skipped, never silently passed.
/// </summary>
public sealed class RazorLanguageServerProbeTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "opendevelop-razor-probe-" + Guid.NewGuid().ToString("N"));

	public RazorLanguageServerProbeTests() => Directory.CreateDirectory(directory);
	public void Dispose()
	{
		try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
	}

	[Fact]
	public async Task AnswersHoverAndDocumentSymbolsForARazorDocumentThroughTheLaunchContract()
	{
		var root = AppContext.BaseDirectory;
		while (root != null && !File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root);
		var deployed = root == null ? null : Path.Combine(root, "AddIns", "LanguageServices", "RazorLanguageServer");
		Assert.SkipUnless(deployed != null && File.Exists(Path.Combine(deployed, RazorLanguageServerPayload.ManifestFileName)),
			"No deployed Razor language-server payload (RoslynLanguageServerVersion empty or AspNetCore not built).");
		var rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
		Assert.SkipUnless(RazorLanguageServerPayload.TryLoad(deployed!, rid, out var payload, out var reason) && payload!.RazorExtension != null,
			$"The deployed payload has no Razor extension for '{rid}': {reason}");
		var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
		Assert.SkipUnless(!string.IsNullOrEmpty(dotnet) && File.Exists(dotnet), "DOTNET_HOST_PATH (the selected SDK host) is not set.");

		var project = Path.Combine(directory, "project");
		Directory.CreateDirectory(project);
		File.WriteAllText(Path.Combine(project, "Web.csproj"), """
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
			  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>
			</Project>
			""");
		const string razor = "@page \"/counter\"\n<h1>Counter</h1>\n<p>Count: @currentCount</p>\n@code {\n    private int currentCount = 0;\n    private void Increment() => currentCount++;\n}\n";
		File.WriteAllText(Path.Combine(project, "Counter.razor"), razor);
		const string page = "@page\n@{ var title = \"Home\"; }\n<h1>@title</h1>\n";
		File.WriteAllText(Path.Combine(project, "Index.cshtml"), page);
		var restore = await RunAsync(dotnet!, project, "restore", "Web.csproj");
		Assert.SkipUnless(restore.ExitCode == 0, "The probe project could not be restored (offline, or no targeting pack): " + restore.Output);

		var start = payload!.CreateStartInfo(dotnet!, project, Path.Combine(directory, "logs"), 5);
		using var process = Process.Start(start)!;
		await using var client = new LspClient(process);
		try {
			var projectUri = new Uri(project + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
			var init = await client.RequestAsync("initialize", new {
				processId = Environment.ProcessId,
				rootUri = projectUri,
				capabilities = new { textDocument = new { completion = new { contextSupport = true, completionItem = new { snippetSupport = true } } } }
			}, TimeSpan.FromSeconds(120));
			Assert.True(init.TryGetProperty("capabilities", out _), "initialize returned no capabilities");
			client.Notify("initialized", new { });
			client.Notify("project/open", new { projects = new[] { projectUri + "/Web.csproj" } });
			await client.WaitForNotificationAsync("workspace/projectInitializationComplete", TimeSpan.FromSeconds(120));

			var documentUri = projectUri + "/Counter.razor";
			client.Notify("textDocument/didOpen", new { textDocument = new { uri = documentUri, languageId = "razor", version = 1, text = razor } });

			// Hover on the Razor expression "@currentCount" (line 2) is a markup position: it only resolves through the
			// Razor cohosting path (generated C#), which is what failed when the extension sat beside the host assemblies.
			var hover = await client.RequestAsync("textDocument/hover", new { textDocument = new { uri = documentUri }, position = new { line = 2, character = 14 } }, TimeSpan.FromSeconds(90));
			Assert.Contains("currentCount", hover.ToString(), StringComparison.Ordinal);
			var completion = await client.RequestAsync("textDocument/completion", new { textDocument = new { uri = documentUri }, position = new { line = 2, character = 20 } }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, completion.ValueKind);
			var definition = await client.RequestAsync("textDocument/definition", new { textDocument = new { uri = documentUri }, position = new { line = 2, character = 14 } }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, definition.ValueKind);

			// Exercise the edit/navigation entry points as real protocol calls. Some Razor
			// versions legitimately return an empty result for these positions, so the
			// probe verifies protocol reachability and accepts either an empty result or a
			// valid LSP payload. A server-side JSON-RPC error still fails the probe.
			var formatting = await client.RequestAsync("textDocument/formatting", new { textDocument = new { uri = documentUri }, options = new { tabSize = 4, insertSpaces = true } }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, formatting.ValueKind);
			var references = await client.RequestAsync("textDocument/references", new { textDocument = new { uri = documentUri }, position = new { line = 2, character = 14 }, context = new { includeDeclaration = false } }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, references.ValueKind);
			var highlights = await client.RequestAsync("textDocument/documentHighlight", new { textDocument = new { uri = documentUri }, position = new { line = 2, character = 14 } }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, highlights.ValueKind);
			var rename = await client.RequestAsync("textDocument/rename", new { textDocument = new { uri = documentUri }, position = new { line = 2, character = 14 }, newName = "renamedCount" }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, rename.ValueKind);
			var codeActions = await client.RequestAsync("textDocument/codeAction", new { textDocument = new { uri = documentUri }, range = new { start = new { line = 2, character = 14 }, end = new { line = 2, character = 25 } }, context = new { diagnostics = Array.Empty<object>() } }, TimeSpan.FromSeconds(90));
			Assert.NotEqual(JsonValueKind.Undefined, codeActions.ValueKind);
			var semanticTokens = await client.RequestAsync("textDocument/semanticTokens/full", new { textDocument = new { uri = documentUri } }, TimeSpan.FromSeconds(90));
			Assert.Equal(JsonValueKind.Object, semanticTokens.ValueKind);
			Assert.True(semanticTokens.TryGetProperty("data", out var tokenData));
			Assert.Equal(JsonValueKind.Array, tokenData.ValueKind);

			var symbols = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = documentUri } }, TimeSpan.FromSeconds(60));
			Assert.Contains("Increment", symbols.ToString(), StringComparison.Ordinal);
			var pageUri = projectUri + "/Index.cshtml";
			client.Notify("textDocument/didOpen", new { textDocument = new { uri = pageUri, languageId = "razor", version = 1, text = page } });
			var pageSymbols = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = pageUri } }, TimeSpan.FromSeconds(60));
			Assert.NotEqual(JsonValueKind.Undefined, pageSymbols.ValueKind);

			// Exercise the co-host's server-to-client HTML delegation with its real checksum and
			// request envelope. The callback is a deterministic stand-in for an HTML server.
			var htmlHover = await client.RequestAsync("textDocument/hover", new { textDocument = new { uri = documentUri }, position = new { line = 1, character = 2 } }, TimeSpan.FromSeconds(60));
			Assert.Contains("html-probe", htmlHover.ToString(), StringComparison.Ordinal);
			Assert.True(client.HtmlForwardCount > 0, "Razor did not forward an HTML request.");

			await client.RequestAsync("shutdown", null, TimeSpan.FromSeconds(30));
			client.Notify("exit", null);
			Assert.True(process.WaitForExit(30_000), "the server did not exit after shutdown/exit");
		}
		finally {
			if (!process.HasExited)
				process.Kill(entireProcessTree: true);
		}
	}

	static async Task<(int ExitCode, string Output)> RunAsync(string fileName, string workingDirectory, params string[] arguments)
	{
		var info = new ProcessStartInfo(fileName) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
		foreach (var argument in arguments) info.ArgumentList.Add(argument);
		using var process = Process.Start(info)!;
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		if (!process.WaitForExit(180_000)) { process.Kill(entireProcessTree: true); return (-1, "timed out"); }
		return (process.ExitCode, await output + await error);
	}

	/// <summary>A minimal JSON-RPC client over the server's stdio (Content-Length framing).</summary>
	sealed class LspClient : IAsyncDisposable
	{
		readonly Process process;
		readonly object gate = new();
		readonly Dictionary<int, TaskCompletionSource<JsonElement>> pending = new();
		readonly Dictionary<string, TaskCompletionSource> notifications = new();
		readonly Task reader;
		readonly RazorHtmlRequestRouter htmlRouter;
		int nextId;
		int htmlForwardCount;
		public int HtmlForwardCount => Volatile.Read(ref htmlForwardCount);

		public LspClient(Process process)
		{
			this.process = process;
			htmlRouter = new RazorHtmlRequestRouter(new RazorHtmlDocumentStore(), (method, uri, text, request, cancellationToken) => {
				Interlocked.Increment(ref htmlForwardCount);
				return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { contents = new { kind = "plaintext", value = "html-probe" } }));
			});
			reader = Task.Run(ReadLoop);
			_ = Task.Run(() => { while (process.StandardError.ReadLine() != null) { } });
		}

		public async Task<JsonElement> RequestAsync(string method, object? parameters, TimeSpan timeout)
		{
			var id = Interlocked.Increment(ref nextId);
			var source = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
			lock (gate) pending[id] = source;
			Send(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
			return await source.Task.WaitAsync(timeout);
		}

		public void Notify(string method, object? parameters) =>
			Send(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

		public Task WaitForNotificationAsync(string method, TimeSpan timeout)
		{
			lock (gate) {
				if (!notifications.TryGetValue(method, out var source))
					notifications[method] = source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				return source.Task.WaitAsync(timeout);
			}
		}

		void Send(object message)
		{
			var body = JsonSerializer.SerializeToUtf8Bytes(message);
			var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
			lock (process) {
				process.StandardInput.BaseStream.Write(header);
				process.StandardInput.BaseStream.Write(body);
				process.StandardInput.BaseStream.Flush();
			}
		}

		void ReadLoop()
		{
			var stream = process.StandardOutput.BaseStream;
			try {
				while (true) {
					var length = -1;
					while (true) {
						var line = ReadHeaderLine(stream);
						if (line == null) return;
						if (line.Length == 0) break;
						if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
							length = int.Parse(line["Content-Length:".Length..].Trim());
					}
					var buffer = new byte[length];
					for (var read = 0; read < length;) {
						var count = stream.Read(buffer, read, length - read);
						if (count == 0) return;
						read += count;
					}
					using var document = JsonDocument.Parse(buffer);
					Dispatch(document.RootElement.Clone());
				}
			}
			catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
			finally {
				lock (gate) {
					foreach (var source in pending.Values) source.TrySetException(new IOException("The language server closed its output."));
				}
			}
		}

		static string? ReadHeaderLine(Stream stream)
		{
			var builder = new StringBuilder();
			while (true) {
				var value = stream.ReadByte();
				if (value < 0) return builder.Length == 0 ? null : builder.ToString();
				if (value == '\n') return builder.ToString().TrimEnd('\r');
				builder.Append((char)value);
			}
		}

		void Dispatch(JsonElement message)
		{
			var hasMethod = message.TryGetProperty("method", out var method);
			if (message.TryGetProperty("id", out var idElement) && !hasMethod && idElement.TryGetInt32(out var id)) {
				TaskCompletionSource<JsonElement>? source;
				lock (gate) pending.Remove(id, out source);
				if (source == null) return;
				if (message.TryGetProperty("error", out var error))
					source.TrySetException(new InvalidOperationException("LSP error: " + error));
				else
					source.TrySetResult(message.TryGetProperty("result", out var result) ? result.Clone() : default);
			}
			else if (hasMethod && message.TryGetProperty("id", out var requestId)) {
				var name = method.GetString();
				object? result = null;
				if (message.TryGetProperty("params", out var parameters)) {
					if (name == "razor/updateHtml") htmlRouter.TryUpdate(parameters);
					else if (name == "textDocument/hover") result = htmlRouter.ForwardAsync(name, parameters, CancellationToken.None).GetAwaiter().GetResult();
				}
				Send(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = JsonSerializer.Deserialize<object>(requestId.GetRawText()), ["result"] = result });
			}
			else if (hasMethod) {
				lock (gate) {
					if (!notifications.TryGetValue(method.GetString()!, out var source))
						notifications[method.GetString()!] = source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
					source.TrySetResult();
				}
			}
		}

		public async ValueTask DisposeAsync()
		{
			try { process.StandardInput.Close(); } catch (IOException) { }
			await Task.WhenAny(reader, Task.Delay(TimeSpan.FromSeconds(5)));
		}
	}
}
