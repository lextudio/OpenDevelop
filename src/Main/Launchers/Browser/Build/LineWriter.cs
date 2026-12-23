using System.Text;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>Hands on what is written, whole lines at a time.</summary>
sealed class LineWriter(Action<string> send) : TextWriter
{
	readonly StringBuilder waiting = new();

	public override Encoding Encoding { get; } = new UTF8Encoding(false);

	public override void Write(char value)
	{
		lock (waiting) {
			waiting.Append(value);
			if (value == '\n')
				Flush();
		}
	}

	public override void Write(string? value)
	{
		lock (waiting) {
			waiting.Append(value);
			if (value?.Contains('\n') == true)
				Flush();
		}
	}

	public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
	public override void WriteLine(string? value) => Write(value + "\n");

	public override void Flush()
	{
		lock (waiting) {
			if (waiting.Length > 0)
				send(waiting.ToString());
			waiting.Clear();
		}
	}
}
