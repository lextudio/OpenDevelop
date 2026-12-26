using System.Runtime.InteropServices;
using System.Text;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What the IDE writes to the debug adapter: "Content-Length: n", an empty line, n bytes of JSON. The worker takes whole messages.</summary>
sealed class DebugAdapterInput(DotnetRun run) : OneWayStream(writes: true)
{
	readonly List<byte> received = [];

	/// <summary>Called when the IDE needs the adapter no longer.</summary>
	public Action? Closed { get; set; }

	protected override void Dispose(bool disposing)
	{
		Closed?.Invoke();
		base.Dispose(disposing);
	}

	public override void Write(ReadOnlySpan<byte> buffer)
	{
		List<string> messages = [];
		lock (received) {
			received.AddRange(buffer);
			while (TakeMessage() is { } message)
				messages.Add(message);
		}
		foreach (string message in messages)
			Dotnet.SendToDebugAdapter(run, message);
	}

	string? TakeMessage()
	{
		const string lengthField = "Content-Length:";
		Span<byte> all = CollectionsMarshal.AsSpan(received);
		int header = all.IndexOf("\r\n\r\n"u8);
		if (header < 0)
			return null;
		string field = Encoding.ASCII.GetString(all[..header]).Split('\n').First(line => line.StartsWith(lengthField, StringComparison.OrdinalIgnoreCase));
		int start = header + 4, end = start + int.Parse(field[lengthField.Length..]);
		if (all.Length < end)
			return null;
		string message = Encoding.UTF8.GetString(all[start..end]);
		received.RemoveRange(0, end);
		return message;
	}
}
