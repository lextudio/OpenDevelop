#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ICSharpCode.XamlBinding
{
	/// <summary>
	/// How to start the language server of one XAML runtime for one project: the same <see cref="Key"/> is one server.
	/// </summary>
	public sealed record XamlServerLaunch(string Key, string Command, string? WorkingDirectory, IReadOnlyList<string> Arguments);

	/// <summary>A started server: its input (the proxy writes to it), its output (the proxy reads it), and what stops it.</summary>
	public sealed record XamlServerConnection(Stream Input, Stream Output, IDisposable Process);

	/// <summary>
	/// One LSP session of the IDE for .xaml files, relayed to the language servers of the files' XAML runtimes. VS gives a
	/// file name extension one language server, while every XAML runtime (Microsoft WPF, LibreWPF, WinUI, Uno, MAUI) has a
	/// server of its own that reads only its own assemblies, so this is the server the IDE sees and it routes each document
	/// to its runtime's server:
	/// <list type="bullet">
	/// <item>It answers <c>initialize</c> itself, with full document sync and the client's own semantic token types as its
	/// legend; each backend's tokens are mapped onto those.</item>
	/// <item>A backend starts on the first document of its runtime and project (<see cref="XamlServerLaunch.Key"/>), with the
	/// client's <c>initialize</c> parameters; a document no runtime serves gets null answers.</item>
	/// <item>A document that no runtime serves when it is opened, such as one opened before its solution, gets its backend as soon
	/// as there is one.</item>
	/// <item>Document requests and notifications go to the document's backend, under ids of the proxy's own; cancellation
	/// follows them. Workspace requests go to every backend and their arrays are joined.</item>
	/// <item>A backend's notifications and requests go to the client, its requests under the proxy's own ids.</item>
	/// <item>A backend that exits fails its pending requests and starts again with the open documents on the next message
	/// for one of them, at most <see cref="MaxStarts"/> times.</item>
	/// </list>
	/// </summary>
	public sealed class XamlLanguageServerProxy
	{
		internal const int MaxStarts = 3;

		readonly LspStream client;
		readonly Func<string, XamlServerLaunch?> resolve;
		readonly Func<XamlServerLaunch, XamlServerConnection> start;
		readonly Action<string> log;
		readonly Func<string, string?>? unavailable;
		readonly HashSet<string> reported = new(StringComparer.Ordinal);
		readonly object gate = new();
		readonly Dictionary<string, Backend> backends = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> starts = new(StringComparer.Ordinal);
		readonly Dictionary<string, Document> documents = new(StringComparer.Ordinal);
		// The client's id of each request a backend answers: (backend, the backend's id).
		readonly ConcurrentDictionary<string, (Backend Backend, long Id)> clientRequests = new(StringComparer.Ordinal);
		// The backend and its own id of each backend request the client answers, by the proxy's id.
		readonly ConcurrentDictionary<long, (Backend Backend, JsonNode? Id)> serverRequests = new();
		long nextServerRequestId;
		JsonObject? initializeParams;
		string[] clientTokenTypes = Array.Empty<string>();
		bool shuttingDown;

		XamlLanguageServerProxy(Stream input, Stream output, Func<string, XamlServerLaunch?> resolve,
			Func<XamlServerLaunch, XamlServerConnection> start, Action<string> log, Func<string, string?>? unavailable)
		{
			this.unavailable = unavailable;
			client = new LspStream(input, output);
			this.resolve = resolve;
			this.start = start;
			this.log = log;
		}

		/// <summary>Serves the client on <paramref name="input"/>/<paramref name="output"/> until it exits or disconnects, then stops every backend.</summary>
		/// <param name="resolve">The server of a .xaml file (a local path), or null when no runtime serves it.</param>
		/// <param name="start">Starts a server.</param>
		/// <param name="log">Receives one line per backend started or lost.</param>
		/// <param name="unavailable">Why a file that no server serves is an error, or null when it is not one.</param>
		/// <param name="watch">Gets an action to call, on any thread, whenever <paramref name="resolve"/> may know more files; the result ends the calls.</param>
		/// <param name="watchProjects">Gets an action to call, on any thread, with the project files whose references or properties have changed: the servers
		/// read those projects again and check their open documents anew. The result ends the calls.</param>
		public static Task RunAsync(Stream input, Stream output, Func<string, XamlServerLaunch?> resolve,
			Func<XamlServerLaunch, XamlServerConnection> start, Action<string> log, CancellationToken cancellationToken,
			Func<string, string?>? unavailable = null, Func<Action, IDisposable>? watch = null,
			Func<Action<IReadOnlyCollection<string>>, IDisposable>? watchProjects = null)
			=> new XamlLanguageServerProxy(input, output, resolve, start, log, unavailable).RunAsync(watch, watchProjects, cancellationToken);

		async Task RunAsync(Func<Action, IDisposable>? watch, Func<Action<IReadOnlyCollection<string>>, IDisposable>? watchProjects, CancellationToken cancellationToken)
		{
			using IDisposable? watching = watch?.Invoke(OpenUnserved);
			using IDisposable? watchingProjects = watchProjects?.Invoke(ProjectsChanged);
			try {
				while (await client.ReadAsync(cancellationToken).ConfigureAwait(false) is { } message) {
					if (await HandleClientMessageAsync(message, cancellationToken).ConfigureAwait(false))
						break;
				}
			} catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) {
			} finally {
				Backend[] all;
				lock (gate) {
					shuttingDown = true;
					all = backends.Values.ToArray();
					backends.Clear();
				}
				foreach (Backend backend in all)
					backend.Stop();
				client.Dispose();
			}
		}

		/// <summary>Handles one message of the client; true after <c>exit</c>.</summary>
		async Task<bool> HandleClientMessageAsync(JsonObject message, CancellationToken cancellationToken)
		{
			string? method = (string?)message["method"];
			JsonNode? id = message["id"];
			if (method == null) {
				// The client's answer to a backend's request.
				if (id != null && long.TryParse(id.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long proxyId)
				    && serverRequests.TryRemove(proxyId, out var request)) {
					message["id"] = request.Id?.DeepClone();
					request.Backend.Send(message);
				}
				return false;
			}
			JsonObject? parameters = message["params"] as JsonObject;
			if (id == null) {
				HandleClientNotification(method, parameters, message);
				return method == "exit";
			}
			switch (method) {
				case "initialize":
					lock (gate)
						initializeParams = parameters?.DeepClone().AsObject() ?? new JsonObject();
					clientTokenTypes = (parameters?["capabilities"]?["textDocument"]?["semanticTokens"]?["tokenTypes"] as JsonArray)?
						.Select(t => (string?)t ?? string.Empty).ToArray() ?? Array.Empty<string>();
					await RespondAsync(id, InitializeResult(), cancellationToken).ConfigureAwait(false);
					break;
				case "shutdown":
					Backend[] all;
					lock (gate) {
						shuttingDown = true;
						all = backends.Values.ToArray();
					}
					await Task.WhenAll(all.Select(b => b.RequestAsync("shutdown", null, TimeSpan.FromSeconds(5)))).ConfigureAwait(false);
					await RespondAsync(id, null, cancellationToken).ConfigureAwait(false);
					break;
				case "workspace/symbol":
				case "workspace/executeCommand":
					_ = FanOutAsync(method, parameters, id, cancellationToken);
					break;
				default:
					string? uri = (string?)parameters?["textDocument"]?["uri"];
					if (uri != null && BackendOf(uri) is { } backend) {
						long backendId = backend.NextId();
						clientRequests[Key(id)] = (backend, backendId);
						backend.Forward(message, backendId, id, method);
					} else {
						await RespondAsync(id, null, cancellationToken).ConfigureAwait(false);
					}
					break;
			}
			return false;
		}

		void HandleClientNotification(string method, JsonObject? parameters, JsonObject message)
		{
			switch (method) {
				case "initialized":
					return; // each backend gets its own
				case "exit":
					Backend[] all;
					lock (gate)
						all = backends.Values.ToArray();
					foreach (Backend backend in all)
						backend.Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "exit" });
					return;
				case "$/cancelRequest":
					if (parameters?["id"] is { } cancelled && clientRequests.TryGetValue(Key(cancelled), out var request))
						request.Backend.Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "$/cancelRequest", ["params"] = new JsonObject { ["id"] = request.Id } });
					return;
				case "textDocument/didOpen":
					Open(parameters?["textDocument"] as JsonObject);
					return;
				case "workspace/didChangeConfiguration":
				case "workspace/didChangeWatchedFiles":
					lock (gate) {
						foreach (Backend backend in backends.Values)
							backend.Send(message.DeepClone().AsObject());
					}
					return;
			}
			string? uri = (string?)parameters?["textDocument"]?["uri"];
			if (uri == null)
				return;
			if (method == "textDocument/didChange" && parameters!["contentChanges"] is JsonArray changes) {
				// The proxy asks for full sync, so the last change is the whole text.
				lock (gate) {
					if (documents.TryGetValue(uri, out Document? document)) {
						if (changes.LastOrDefault() is JsonObject last && last["range"] == null && (string?)last["text"] is { } text)
							document.Text = text;
						if ((int?)parameters["textDocument"]?["version"] is int version)
							document.Version = version;
					}
				}
			}
			Backend? target = BackendOf(uri);
			if (method == "textDocument/didClose") {
				lock (gate)
					documents.Remove(uri);
				Report(uri, null);
			}
			target?.Send(message);
		}

		void Open(JsonObject? textDocument)
		{
			string? uri = (string?)textDocument?["uri"];
			if (uri == null)
				return;
			var document = new Document(uri, (string?)textDocument!["languageId"] ?? "xaml",
				(int?)textDocument["version"] ?? 0, (string?)textDocument["text"] ?? string.Empty);
			lock (gate)
				documents[uri] = document;
			Serve(uri, document);
		}

		/// <summary>Tells every server that project files have changed. A server that knows none of them does nothing.</summary>
		void ProjectsChanged(IReadOnlyCollection<string> projectFiles)
		{
			const int changed = 2; // FileChangeType.Changed
			var message = new JsonObject {
				["jsonrpc"] = "2.0",
				["method"] = "workspace/didChangeWatchedFiles",
				["params"] = new JsonObject {
					["changes"] = new JsonArray(projectFiles.Select(file => (JsonNode?)new JsonObject { ["uri"] = new Uri(file).AbsoluteUri, ["type"] = changed }).ToArray()),
				},
			};
			lock (gate) {
				foreach (Backend backend in backends.Values)
					backend.Send(message.DeepClone().AsObject());
			}
		}

		/// <summary>Looks again for the servers of the open documents that have none.</summary>
		void OpenUnserved()
		{
			KeyValuePair<string, Document>[] unserved;
			lock (gate)
				unserved = documents.Where(d => d.Value.Launch == null).ToArray();
			foreach (var (uri, document) in unserved)
				Serve(uri, document);
		}

		/// <summary>Opens a document in the server of its runtime, or shows why there is none.</summary>
		void Serve(string uri, Document document)
		{
			XamlServerLaunch? launch = null;
			string? error = null;
			try {
				if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.IsFile) {
					launch = resolve(parsed.LocalPath);
					if (launch == null)
						error = unavailable?.Invoke(parsed.LocalPath);
				}
			} catch (Exception ex) {
				log($"XAML language server proxy: cannot resolve the server of {uri}: {ex.Message}");
				error = string.Format(ICSharpCode.Core.ResourceService.GetString("Xaml.Unavailable.CannotTell")
					?? "No XAML language support: cannot tell which language server serves this file. {0}", ex.Message);
			}
			lock (gate) {
				// Closed, opened again or served meanwhile.
				if (!documents.TryGetValue(uri, out Document? current) || current != document || document.Launch != null)
					return;
				if (launch != null) {
					document.Launch = launch;
					Backend? backend = GetOrStart(launch, out bool started);
					if (backend == null && starts.GetValueOrDefault(launch.Key) >= MaxStarts)
						error = string.Format(ICSharpCode.Core.ResourceService.GetString("Xaml.Unavailable.ServerStopped")
							?? "No XAML language support: the language server of this file stopped {0} times and is not started again.", MaxStarts);
					// A new backend opens every document of its key itself. Sent here, so that no change of the text comes first.
					if (!started)
						backend?.Send(document.DidOpen());
				}
				Report(uri, error);
			}
		}

		/// <summary>Shows <paramref name="error"/> on the first line of a file the proxy cannot serve; null takes it back.</summary>
		void Report(string uri, string? error)
		{
			lock (gate) {
				if (error != null)
					reported.Add(uri);
				else if (!reported.Remove(uri))
					return;
			}
			var diagnostics = new JsonArray();
			if (error != null) {
				JsonObject Position(int character) => new() { ["line"] = 0, ["character"] = character };
				diagnostics.Add(new JsonObject {
					["range"] = new JsonObject { ["start"] = Position(0), ["end"] = Position(1) },
					["severity"] = 1,
					["source"] = "XAML",
					["message"] = error,
				});
			}
			_ = client.WriteAsync(new JsonObject {
				["jsonrpc"] = "2.0",
				["method"] = "textDocument/publishDiagnostics",
				["params"] = new JsonObject { ["uri"] = uri, ["diagnostics"] = diagnostics },
			}, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
		}

		string[] DocumentsOf(string key)
		{
			lock (gate)
				return documents.Where(d => d.Value.Launch?.Key == key).Select(d => d.Key).ToArray();
		}

		/// <summary>The running backend of a document, started (again) if it has none.</summary>
		Backend? BackendOf(string uri)
		{
			lock (gate) {
				if (!documents.TryGetValue(uri, out Document? document) || document.Launch == null)
					return null;
				return GetOrStart(document.Launch, out _);
			}
		}

		Backend? GetOrStart(XamlServerLaunch launch, out bool started)
		{
			started = false;
			if (backends.TryGetValue(launch.Key, out Backend? running))
				return running;
			if (shuttingDown || initializeParams == null)
				return null;
			int count = starts.TryGetValue(launch.Key, out int previous) ? previous : 0;
			if (count >= MaxStarts)
				return null;
			starts[launch.Key] = count + 1;
			var backend = new Backend(this, launch);
			backends[launch.Key] = backend;
			started = true;
			JsonObject[] opens = documents.Values.Where(d => d.Launch?.Key == launch.Key).Select(d => d.DidOpen()).ToArray();
			backend.Start(initializeParams.DeepClone().AsObject(), opens);
			return backend;
		}

		async Task FanOutAsync(string method, JsonObject? parameters, JsonNode id, CancellationToken cancellationToken)
		{
			Backend[] all;
			lock (gate)
				all = backends.Values.ToArray();
			JsonNode?[] results = await Task.WhenAll(all.Select(b => b.RequestAsync(method, parameters?.DeepClone(), TimeSpan.FromSeconds(30)))).ConfigureAwait(false);
			JsonNode? result;
			if (method == "workspace/symbol") {
				var joined = new JsonArray();
				foreach (JsonArray array in results.OfType<JsonArray>())
					foreach (JsonNode? item in array)
						joined.Add(item?.DeepClone());
				result = joined;
			} else {
				result = results.FirstOrDefault(r => r != null)?.DeepClone();
			}
			try {
				await RespondAsync(id, result, cancellationToken).ConfigureAwait(false);
			} catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) {
			}
		}

		Task RespondAsync(JsonNode id, JsonNode? result, CancellationToken cancellationToken)
			=> client.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }, cancellationToken);

		JsonObject InitializeResult() => new() {
			["capabilities"] = new JsonObject {
				["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 1, ["save"] = new JsonObject { ["includeText"] = false } },
				["completionProvider"] = new JsonObject { ["resolveProvider"] = true, ["triggerCharacters"] = new JsonArray("<", " ", ".", ":", "\"", "=", "{", "/"),
					// Elements, attributes and values are taken by the key that goes on behind them.
					["allCommitCharacters"] = new JsonArray(" ", ".", ":", "=", "\"", "'", "/", ">", ",", "{", "}") },
				["hoverProvider"] = true,
				["signatureHelpProvider"] = new JsonObject(),
				["definitionProvider"] = true,
				["referencesProvider"] = true,
				["documentHighlightProvider"] = true,
				["documentSymbolProvider"] = true,
				["workspaceSymbolProvider"] = true,
				["codeActionProvider"] = true,
				["documentFormattingProvider"] = true,
				["documentRangeFormattingProvider"] = true,
				["renameProvider"] = true,
				["foldingRangeProvider"] = true,
				["selectionRangeProvider"] = true,
				["linkedEditingRangeProvider"] = true,
				["documentLinkProvider"] = new JsonObject(),
				["colorProvider"] = true,
				["semanticTokensProvider"] = new JsonObject {
					["legend"] = new JsonObject {
						["tokenTypes"] = new JsonArray(clientTokenTypes.Select(t => (JsonNode?)t).ToArray()),
						["tokenModifiers"] = new JsonArray(),
					},
					["full"] = true,
					["range"] = true,
				},
			},
			["serverInfo"] = new JsonObject { ["name"] = "OpenDevelop XAML language server proxy" },
		};

		static string Key(JsonNode id) => id.ToJsonString();

		/// <summary>
		/// <paramref name="data"/> (relative LSP semantic tokens in <paramref name="legend"/>'s types) in the client's types,
		/// without modifiers; a token whose type the client does not know is dropped.
		/// </summary>
		internal static JsonArray MapSemanticTokens(JsonArray data, IReadOnlyList<string> legend, IReadOnlyList<string> clientTypes)
		{
			var mapped = new JsonArray();
			int line = 0, character = 0, lastLine = 0, lastCharacter = 0;
			for (int i = 0; i + 4 < data.Count; i += 5) {
				int deltaLine = (int?)data[i] ?? 0, deltaCharacter = (int?)data[i + 1] ?? 0;
				int length = (int?)data[i + 2] ?? 0, type = (int?)data[i + 3] ?? -1;
				character = deltaLine == 0 ? character + deltaCharacter : deltaCharacter;
				line += deltaLine;
				int clientType = type >= 0 && type < legend.Count ? IndexOf(clientTypes, legend[type]) : -1;
				if (clientType < 0)
					continue;
				mapped.Add(line - lastLine);
				mapped.Add(line == lastLine ? character - lastCharacter : character);
				mapped.Add(length);
				mapped.Add(clientType);
				mapped.Add(0);
				lastLine = line;
				lastCharacter = character;
			}
			return mapped;
		}

		static int IndexOf(IReadOnlyList<string> list, string value)
		{
			for (int i = 0; i < list.Count; i++)
				if (string.Equals(list[i], value, StringComparison.Ordinal))
					return i;
			return -1;
		}

		sealed class Document(string uri, string languageId, int version, string text)
		{
			/// <summary>Null while no server serves it.</summary>
			public XamlServerLaunch? Launch { get; set; }
			public int Version { get; set; } = version;
			public string Text { get; set; } = text;

			public JsonObject DidOpen() => new() {
				["jsonrpc"] = "2.0",
				["method"] = "textDocument/didOpen",
				["params"] = new JsonObject {
					["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = languageId, ["version"] = Version, ["text"] = Text },
				},
			};
		}

		/// <summary>One running server. Messages queue until its initialize handshake is done, then go out in order.</summary>
		sealed class Backend
		{
			readonly XamlLanguageServerProxy proxy;
			readonly XamlServerLaunch launch;
			readonly Channel<JsonObject> outbox = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions { SingleReader = true });
			// The client's request each backend id answers (with its method), or the proxy's own request.
			readonly ConcurrentDictionary<long, (JsonNode? ClientId, string Method, TaskCompletionSource<JsonNode?>? Own)> pending = new();
			LspStream? stream;
			IDisposable? process;
			string[] legend = Array.Empty<string>();
			long nextId;
			int stopped;

			public Backend(XamlLanguageServerProxy proxy, XamlServerLaunch launch)
			{
				this.proxy = proxy;
				this.launch = launch;
			}

			public long NextId() => Interlocked.Increment(ref nextId);

			public void Start(JsonObject initializeParams, IReadOnlyList<JsonObject> opens)
			{
				_ = Task.Run(async () => {
					try {
						XamlServerConnection connection = proxy.start(launch);
						stream = new LspStream(connection.Output, connection.Input);
						// A full fence, as Stop's write of stopped is: one of the two sees the other.
						Interlocked.Exchange(ref process, connection.Process);
						// Stopped while the process was starting: Stop found nothing to stop, so stop it here.
						if (Volatile.Read(ref stopped) != 0) {
							Dispose();
							return;
						}
						proxy.log($"XAML language server proxy: started {launch.Command} {string.Join(" ", launch.Arguments)}");
						_ = ReadAsync();
						long id = NextId();
						var initialized = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
						pending[id] = (null, "initialize", initialized);
						await stream.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "initialize", ["params"] = initializeParams }, CancellationToken.None).ConfigureAwait(false);
						JsonNode? result = await initialized.Task.ConfigureAwait(false);
						legend = (result?["capabilities"]?["semanticTokensProvider"]?["legend"]?["tokenTypes"] as JsonArray)?
							.Select(t => (string?)t ?? string.Empty).ToArray() ?? Array.Empty<string>();
						await stream.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "initialized", ["params"] = new JsonObject() }, CancellationToken.None).ConfigureAwait(false);
						foreach (string uri in proxy.DocumentsOf(launch.Key))
							proxy.Report(uri, null);
						foreach (JsonObject open in opens)
							await stream.WriteAsync(open, CancellationToken.None).ConfigureAwait(false);
						await foreach (JsonObject message in outbox.Reader.ReadAllAsync().ConfigureAwait(false))
							await stream.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
					} catch (Exception ex) {
						Lost(ex.Message);
					}
				});
			}

			public void Send(JsonObject message) => outbox.Writer.TryWrite(message);

			/// <summary>Sends the client's request under <paramref name="backendId"/>; its answer goes back under <paramref name="clientId"/>.</summary>
			public void Forward(JsonObject message, long backendId, JsonNode clientId, string method)
			{
				pending[backendId] = (clientId.DeepClone(), method, null);
				message["id"] = backendId;
				if (Volatile.Read(ref stopped) != 0 || !outbox.Writer.TryWrite(message))
					Fail(backendId);
			}

			/// <summary>The proxy's own request: its result, or null when the backend fails or <paramref name="timeout"/> passes.</summary>
			public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, TimeSpan timeout)
			{
				long id = NextId();
				var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
				pending[id] = (null, method, answer);
				if (!outbox.Writer.TryWrite(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }))
					return null;
				try {
					return await answer.Task.WaitAsync(timeout).ConfigureAwait(false);
				} catch (Exception) {
					pending.TryRemove(id, out _);
					return null;
				}
			}

			async Task ReadAsync()
			{
				string reason = "its connection ended";
				try {
					while (await stream!.ReadAsync(CancellationToken.None).ConfigureAwait(false) is { } message)
						await HandleAsync(message).ConfigureAwait(false);
				} catch (Exception ex) {
					reason = ex.Message;
				}
				Lost(reason);
			}

			async Task HandleAsync(JsonObject message)
			{
				string? method = (string?)message["method"];
				JsonNode? id = message["id"];
				if (method == null) {
					if (id == null || !long.TryParse(id.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long backendId)
					    || !pending.TryRemove(backendId, out var request))
						return;
					if (request.Own != null) {
						if (message["error"] != null)
							request.Own.TrySetException(new InvalidOperationException(message["error"]!.ToJsonString()));
						else
							request.Own.TrySetResult(message["result"]?.DeepClone());
						return;
					}
					proxy.clientRequests.TryRemove(Key(request.ClientId!), out _);
					message["id"] = request.ClientId;
					if (request.Method.StartsWith("textDocument/semanticTokens/", StringComparison.Ordinal)
					    && proxy.clientTokenTypes.Length > 0 && message["result"] is JsonObject tokens && tokens["data"] is JsonArray data)
						tokens["data"] = MapSemanticTokens(data, legend, proxy.clientTokenTypes);
					await proxy.client.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
				} else if (id != null) {
					long proxyId = Interlocked.Increment(ref proxy.nextServerRequestId);
					proxy.serverRequests[proxyId] = (this, id.DeepClone());
					message["id"] = proxyId;
					await proxy.client.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
				} else {
					await proxy.client.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
				}
			}

			void Fail(long backendId)
			{
				if (!pending.TryRemove(backendId, out var request))
					return;
				if (request.Own != null) {
					request.Own.TrySetResult(null);
					return;
				}
				proxy.clientRequests.TryRemove(Key(request.ClientId!), out _);
				_ = proxy.client.WriteAsync(new JsonObject {
					["jsonrpc"] = "2.0",
					["id"] = request.ClientId,
					["error"] = new JsonObject { ["code"] = -32603, ["message"] = "The XAML language server of this document stopped." },
				}, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
			}

			void Lost(string reason)
			{
				if (Interlocked.Exchange(ref stopped, 1) != 0)
					return;
				bool expected;
				lock (proxy.gate) {
					expected = proxy.shuttingDown;
					if (proxy.backends.TryGetValue(launch.Key, out Backend? current) && current == this)
						proxy.backends.Remove(launch.Key);
				}
				if (!expected) {
					proxy.log($"XAML language server proxy: lost {launch.Command} {string.Join(" ", launch.Arguments)} ({reason})");
					foreach (string uri in proxy.DocumentsOf(launch.Key))
						proxy.Report(uri, "The XAML language server of this file stopped: " + reason);
				}
				outbox.Writer.TryComplete();
				foreach (long id in pending.Keys.ToArray())
					Fail(id);
				foreach (var request in proxy.serverRequests.Where(r => r.Value.Backend == this).ToArray())
					proxy.serverRequests.TryRemove(request.Key, out _);
				Dispose();
			}

			public void Stop()
			{
				Interlocked.Exchange(ref stopped, 1);
				outbox.Writer.TryComplete();
				foreach (long id in pending.Keys.ToArray())
					Fail(id);
				Dispose();
			}

			void Dispose()
			{
				try { process?.Dispose(); } catch (Exception) { }
				stream?.Dispose();
			}
		}
	}

	/// <summary>LSP messages (Content-Length framed JSON) over a pair of streams; writes are serialized.</summary>
	sealed class LspStream : IDisposable
	{
		readonly Stream input;
		readonly Stream output;
		readonly SemaphoreSlim writeLock = new(1, 1);

		public LspStream(Stream input, Stream output)
		{
			this.input = new BufferedStream(input);
			this.output = output;
		}

		/// <summary>The next message, or null at the end of the stream.</summary>
		public async Task<JsonObject?> ReadAsync(CancellationToken cancellationToken)
		{
			while (true) {
				int length = -1;
				var header = new StringBuilder();
				var one = new byte[1];
				while (true) {
					if (await input.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 0)
						return null;
					if (one[0] == (byte)'\n') {
						string line = header.ToString().TrimEnd('\r');
						header.Clear();
						if (line.Length == 0)
							break;
						int colon = line.IndexOf(':');
						if (colon > 0 && line.Substring(0, colon).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
							length = int.Parse(line.Substring(colon + 1).Trim(), CultureInfo.InvariantCulture);
					} else {
						header.Append((char)one[0]);
					}
				}
				if (length < 0)
					continue;
				var body = new byte[length];
				await input.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
				if (JsonNode.Parse(body) is JsonObject message)
					return message;
			}
		}

		public async Task WriteAsync(JsonObject message, CancellationToken cancellationToken)
		{
			byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
			byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
			await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
				await output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
				await output.FlushAsync(cancellationToken).ConfigureAwait(false);
			} finally {
				writeLock.Release();
			}
		}

		public void Dispose()
		{
			try { input.Dispose(); } catch (Exception) { }
			try { output.Dispose(); } catch (Exception) { }
		}
	}
}
