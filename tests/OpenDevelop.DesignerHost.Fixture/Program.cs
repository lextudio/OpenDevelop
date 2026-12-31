// The smallest design host that opens a document: JSON-RPC with Content-Length headers over the loopback port.

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

if (Environment.GetEnvironmentVariable("DESIGNER_HOST_FIXTURE_FAILS") != null) {
	Console.Error.WriteLine("no display");
	return 3;
}

string Argument(string name) => args[Array.IndexOf(args, name) + 1];
string token = Argument("--token"), sessionId = "";

using var client = new TcpClient();
await client.ConnectAsync(IPAddress.Loopback, int.Parse(Argument("--port")));
using var stream = client.GetStream();
while (await ReadAsync() is { } message) {
	using (message) {
		var call = message.RootElement;
		string method = call.GetProperty("method").GetString()!;
		if (call.TryGetProperty("id", out var id)) {
			object? answer = Answer(method, call);
			await WriteAsync(new { jsonrpc = "2.0", id, result = answer });
		}
		if (method == "shutdown")
			break;
	}
}
return 0;

object? Answer(string method, JsonElement call)
{
	switch (method) {
		case "initialize":
			var asked = call.GetProperty("params");
			if (asked.GetProperty("token").GetString() != token)
				throw new InvalidOperationException("wrong token");
			sessionId = asked.GetProperty("sessionId").GetString()!;
			return new {
				ProtocolVersion = asked.GetProperty("protocolVersion").GetInt32(), Runtime = "fixture", ProcessId = Environment.ProcessId, SessionId = sessionId,
				Capabilities = new { Runtime = "fixture", Toolbox = new[] { new { Name = "TButton", TypeName = "TButton", Category = "Standard" } } },
			};
		case "session/open":
			var snapshot = call.GetProperty("params").GetProperty("request").GetProperty("Snapshot");
			return new {
				SessionId = sessionId, DocumentId = snapshot.GetProperty("DocumentId").GetString(), Version = snapshot.GetProperty("Version").GetInt64(), Accepted = true,
				RootType = snapshot.GetProperty("Files")[0].GetProperty("Text").GetString(),
				Tree = new { Id = "Form1", Type = "TForm1", Width = 320.5, Height = 240 },
			};
		default:
			return null;
	}
}

// Null when the IDE closed the connection.
async Task<JsonDocument?> ReadAsync()
{
	var header = new StringBuilder();
	var one = new byte[1];
	while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
		if (await stream.ReadAsync(one) == 0)
			return null;
		header.Append((char)one[0]);
	}
	string length = header.ToString().Split("\r\n").First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
	var body = new byte[int.Parse(length.Substring("Content-Length:".Length))];
	await stream.ReadExactlyAsync(body);
	return JsonDocument.Parse(body);
}

async Task WriteAsync(object message)
{
	byte[] body = JsonSerializer.SerializeToUtf8Bytes(message);
	await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
	await stream.WriteAsync(body);
}
