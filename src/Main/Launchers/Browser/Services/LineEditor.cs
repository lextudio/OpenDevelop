using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Reads one line from a terminal, with editing. A command line also gets history, completion and Ctrl+C.</summary>
sealed partial class LineEditor(Terminal terminal, CommandLine? commands = null)
{
	readonly StringBuilder line = new();
	string prompt = "";
	int cursor;
	/// <summary>The row of the cursor, counted from the prompt's.</summary>
	int row;

	/// <returns>Null at the end of the input, Ctrl+D.</returns>
	public async Task<string?> ReadLine()
	{
		prompt = terminal.CursorLine;
		int historyPosition = commands?.History.Count ?? 0;
		string draft = "";
		while (true) {
			string key = await terminal.ReadKey();
			switch (key) {
				case "\r" or "\n":
					MoveTo(line.Length);
					terminal.Print("\n");
					return line.ToString();
				case "\x04" when line.Length == 0: // Ctrl+D
					terminal.Print("\n");
					return null;
				case "\x7f" or "\b":
					Delete(cursor - LengthBefore(), cursor);
					break;
				case "\x1b[3~" or "\x04": // Delete, Ctrl+D
					Delete(cursor, cursor + LengthAfter());
					break;
				case "\x15": // Ctrl+U
					Delete(0, cursor);
					break;
				case "\x0b": // Ctrl+K
					Delete(cursor, line.Length);
					break;
				case "\x17": // Ctrl+W
					Delete(WordStart(), cursor);
					break;
				case "\x1b[D" or "\x1bOD" or "\x02": // Left, Ctrl+B
					MoveTo(cursor - LengthBefore());
					break;
				case "\x1b[C" or "\x1bOC" or "\x06": // Right, Ctrl+F
					MoveTo(cursor + LengthAfter());
					break;
				case "\x1b[H" or "\x1bOH" or "\x01": // Home, Ctrl+A
					MoveTo(0);
					break;
				case "\x1b[F" or "\x1bOF" or "\x05": // End, Ctrl+E
					MoveTo(line.Length);
					break;
				case "\x03" when commands != null: // Ctrl+C
					MoveTo(line.Length);
					terminal.Print("^C\n");
					return "";
				case "\x0c" when commands != null: // Ctrl+L
					row = 0;
					terminal.PrintRaw("\x1b[H\x1b[2J");
					Draw();
					break;
				case "\x1b[A" or "\x1bOA" or "\x10" when commands != null: // Up, Ctrl+P
					if (historyPosition > 0) {
						if (historyPosition == commands.History.Count)
							draft = line.ToString();
						Replace(commands.History[--historyPosition]);
					}
					break;
				case "\x1b[B" or "\x1bOB" or "\x0e" when commands != null: // Down, Ctrl+N
					if (historyPosition < commands.History.Count)
						Replace(++historyPosition == commands.History.Count ? draft : commands.History[historyPosition]);
					break;
				case "\t" when commands != null:
					Complete(commands);
					break;
				case [>= ' ' and not '\x7f', ..]:
					Insert(key);
					break;
			}
		}
	}

	int LengthBefore() => cursor == 0 ? 0 : cursor > 1 && char.IsLowSurrogate(line[cursor - 1]) ? 2 : 1;

	int LengthAfter() => cursor == line.Length ? 0 : cursor + 1 < line.Length && char.IsHighSurrogate(line[cursor]) ? 2 : 1;

	int WordStart()
	{
		int start = cursor;
		while (start > 0 && line[start - 1] == ' ')
			start--;
		while (start > 0 && line[start - 1] != ' ')
			start--;
		return start;
	}

	void MoveTo(int position)
	{
		cursor = position;
		Draw();
	}

	void Delete(int start, int end)
	{
		if (start == end)
			return;
		line.Remove(start, end - start);
		MoveTo(start);
	}

	void Replace(string text)
	{
		line.Clear().Append(text);
		MoveTo(text.Length);
	}

	void Insert(string text)
	{
		line.Insert(cursor, text);
		cursor += text.Length;
		// Printing is enough at the end of the line, unless the cursor reached the next row.
		if (cursor == line.Length && Width(prompt + line) % Columns > Width(text))
			terminal.PrintRaw(text);
		else
			Draw();
	}

	void Complete(CommandLine commands)
	{
		string head = line.ToString(0, cursor);
		int start = head.LastIndexOf(' ') + 1;
		List<string> found = commands.Complete(head[start..], isCommand: start == 0);
		if (found.Count == 0)
			return;
		string common = found.Aggregate((a, b) => a[..a.Zip(b).TakeWhile(pair => pair.First == pair.Second).Count()]);
		if (common.Length > cursor - start) {
			line.Remove(start, cursor - start).Insert(start, common);
			MoveTo(start + common.Length);
		} else if (found.Count > 1) {
			int position = cursor;
			MoveTo(line.Length);
			terminal.PrintRaw("\r\n" + string.Join("  ", found.Take(200).Select(name => Path.GetFileName(name.TrimEnd('/', ' ')))) + "\r\n");
			row = 0;
			MoveTo(position);
		}
	}

	int Columns => Math.Max(2, terminal.Columns);

	void Draw()
	{
		string text = line.ToString();
		int before = Width(prompt + text[..cursor]), all = Width(prompt + text);
		var output = new StringBuilder();
		if (row > 0)
			output.Append($"\x1b[{row}A");
		output.Append("\r\x1b[J").Append(prompt).Append(text);
		if (all > 0 && all % Columns == 0)
			output.Append("\r\n"); // A terminal keeps the cursor at the right edge until the next character.
		row = before / Columns;
		if (all / Columns > row)
			output.Append($"\x1b[{all / Columns - row}A");
		output.Append('\r');
		if (before % Columns > 0)
			output.Append($"\x1b[{before % Columns}C");
		terminal.PrintRaw(output.ToString());
	}

	[GeneratedRegex("\x1b\\[[0-9;?]*[@-~]|\x1b\\][^\x07]*\x07")]
	private static partial Regex EscapeSequences();

	/// <summary>How many cells a text takes.</summary>
	public static int Width(string text) => EscapeSequences().Replace(text, "").EnumerateRunes().Sum(Width);

	static int Width(Rune character)
	{
		if (Rune.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Control)
			return 0;
		return character.Value is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
			or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF or >= 0x20000 and <= 0x3FFFD ? 2 : 1;
	}
}
