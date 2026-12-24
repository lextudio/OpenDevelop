using System.Text;
using System.Text.RegularExpressions;

namespace OpenDevelop.CSharpInteractive;

/// <summary>Reads an entry of one or more lines, with history and completion.</summary>
/// <param name="isComplete">Whether Enter runs the entry; else it begins a new line.</param>
/// <param name="complete">For the text before the caret: where the word starts, and the names that fit.</param>
sealed class LineEditor(Func<string, bool> isComplete, Func<string, (int Start, IReadOnlyList<string> Names)> complete)
{
	const string FirstPrompt = "> ", NextPrompt = ". ";
	const int Indent = 4;

	readonly List<string> history = [];
	readonly StringBuilder text = new();
	int caret;
	int caretRow; // of the screen, from the row of the first prompt
	int shown; // the entry of the history, or its count for a new one
	string draft = "";

	/// <summary>The entry, or null at the end of the input.</summary>
	public string? Read()
	{
		if (Console.IsInputRedirected)
			return ReadRedirected();
		Console.TreatControlCAsInput = true;
		try {
			return ReadKeys();
		} finally {
			Console.TreatControlCAsInput = false; // It stops the running code then.
		}
	}

	string? ReadKeys()
	{
		text.Clear();
		caret = caretRow = 0;
		shown = history.Count;
		Draw();
		while (true) {
			var key = ReadKey();
			bool control = key.Modifiers.HasFlag(ConsoleModifiers.Control), alt = key.Modifiers.HasFlag(ConsoleModifiers.Alt);
			switch (key.Key) {
				case ConsoleKey.Enter:
					string entry = text.ToString();
					if (!control && (alt || key.Modifiers.HasFlag(ConsoleModifiers.Shift) || caret == text.Length && !isComplete(entry))) {
						Insert("\n" + (Console.KeyAvailable ? "" : IndentationOfLine())); // Pasted code has its own.
						break;
					}
					caret = text.Length;
					Draw();
					Console.WriteLine();
					Remember(entry);
					return entry;
				case ConsoleKey.D when control && text.Length == 0:
					Console.WriteLine();
					return null;
				case ConsoleKey.C when control:
					caret = text.Length;
					Draw();
					Console.WriteLine();
					text.Clear();
					caret = caretRow = 0;
					break;
				case ConsoleKey.UpArrow when alt:
					ShowHistory(-1, control);
					break;
				case ConsoleKey.DownArrow when alt:
					ShowHistory(1, control);
					break;
				case ConsoleKey.Tab:
				case ConsoleKey.Spacebar when control:
					Complete();
					break;
				case ConsoleKey.Backspace when caret > 0:
					int count = caret > 1 && char.IsLowSurrogate(text[caret - 1]) ? 2 : 1;
					text.Remove(caret -= count, count);
					break;
				case ConsoleKey.Delete when caret < text.Length:
					text.Remove(caret, 1);
					break;
				case ConsoleKey.LeftArrow:
					caret = Math.Max(0, caret - 1);
					break;
				case ConsoleKey.RightArrow:
					caret = Math.Min(text.Length, caret + 1);
					break;
				case ConsoleKey.Home:
				case ConsoleKey.A when control:
					caret = LineStart(caret);
					break;
				case ConsoleKey.End:
				case ConsoleKey.E when control:
					caret = LineEnd(caret);
					break;
				case ConsoleKey.U when control:
				case ConsoleKey.Escape:
					text.Clear();
					caret = 0;
					break;
				case ConsoleKey.UpArrow when LineStart(caret) is var start && start > 0 && shown == history.Count:
					caret = Math.Min(LineStart(start - 1) + caret - start, start - 1);
					break;
				case ConsoleKey.DownArrow when LineEnd(caret) is var end && end < text.Length && shown == history.Count:
					caret = Math.Min(end + 1 + caret - LineStart(caret), LineEnd(end + 1));
					break;
				case ConsoleKey.UpArrow:
					ShowHistory(-1, false);
					break;
				case ConsoleKey.DownArrow:
					ShowHistory(1, false);
					break;
				default:
					if (char.IsControl(key.KeyChar))
						break;
					int line = LineStart(caret);
					if (key.KeyChar == '}' && !Console.KeyAvailable && caret - line >= Indent && string.IsNullOrWhiteSpace(text.ToString(line, caret - line)))
						text.Remove(caret -= Indent, Indent);
					Insert(key.KeyChar.ToString());
					break;
			}
			// What was pasted is drawn once.
			if (!Console.KeyAvailable)
				Draw();
		}
	}

	/// <summary>A key, also one with Shift or Ctrl that the terminal reports in a way that <see cref="Console.ReadKey(bool)"/> does not know.</summary>
	static ConsoleKeyInfo ReadKey()
	{
		var key = Console.ReadKey(intercept: true);
		if (key.KeyChar == '\0' && key.Key is ConsoleKey.None or ConsoleKey.D2 or ConsoleKey.Spacebar && key.Modifiers.HasFlag(ConsoleModifiers.Control))
			return new('\0', ConsoleKey.Spacebar, false, false, true);
		if (key.Key != ConsoleKey.Escape || !Console.KeyAvailable)
			return key;
		string sequence = "";
		do
			sequence += Console.ReadKey(intercept: true).KeyChar;
		while (Console.KeyAvailable && sequence[0] is '[' or 'O' && !(sequence.Length > 1 && sequence[^1] is >= '@' and <= '~'));
		if (sequence == "\r")
			return new('\r', ConsoleKey.Enter, false, true, false);
		// Enter with modifiers: xterm's form, which Ghostty uses, and the one of the kitty protocol.
		if (Regex.Match(sequence, @"^\[(?:27;(\d+);13~|13;(\d+)u)$") is { Success: true } enter) {
			int modifiers = int.Parse(enter.Groups[1].Success ? enter.Groups[1].Value : enter.Groups[2].Value) - 1;
			return new('\r', ConsoleKey.Enter, (modifiers & 1) != 0, (modifiers & 2) != 0, (modifiers & 4) != 0);
		}
		return default; // Another key without a meaning here.
	}

	/// <summary>Draws code that came another way as if it had been typed, in place of what the last call of <see cref="Read"/> returned.</summary>
	public void ShowAsTyped(string entry)
	{
		if (Console.IsInputRedirected)
			return;
		Console.Write("\e[A");
		text.Clear().Append(entry);
		caret = text.Length;
		Draw();
		Console.WriteLine();
		if (history.Count > 0)
			history.RemoveAt(history.Count - 1);
		Remember(entry);
	}

	string? ReadRedirected()
	{
		string? entry = Console.ReadLine();
		while (entry != null && !isComplete(entry) && Console.ReadLine() is { } line)
			entry += "\n" + line;
		return entry;
	}

	void Remember(string entry)
	{
		if (!string.IsNullOrWhiteSpace(entry) && (history.Count == 0 || history[^1] != entry))
			history.Add(entry);
	}

	/// <param name="beginsAlike">Only entries that begin with what the user typed.</param>
	void ShowHistory(int step, bool beginsAlike)
	{
		if (shown == history.Count)
			draft = text.ToString();
		int index = shown + step;
		while (beginsAlike && index >= 0 && index < history.Count && !history[index].StartsWith(draft, StringComparison.Ordinal))
			index += step;
		if (index < 0 || index > history.Count)
			return;
		shown = index;
		text.Clear().Append(index == history.Count ? draft : history[index]);
		caret = text.Length;
	}

	void Insert(string added)
	{
		text.Insert(caret, added);
		caret += added.Length;
	}

	void Complete()
	{
		if (string.IsNullOrWhiteSpace(text.ToString(LineStart(caret), caret - LineStart(caret)))) {
			Insert(new string(' ', Indent));
			return;
		}
		var (start, names) = complete(text.ToString(0, caret));
		if (names.Count == 0)
			return;
		string shared = names[0];
		foreach (string name in names)
			while (!name.StartsWith(shared, StringComparison.OrdinalIgnoreCase))
				shared = shared[..^1];
		if (names.Count == 1 || shared.Length > caret - start) {
			text.Remove(start, caret - start);
			caret = start;
			Insert(shared);
			return;
		}
		int width = names.Max(name => name.Length) + 2, columns = Math.Max(1, Console.WindowWidth / width);
		Console.WriteLine();
		foreach (string[] row in names.Chunk(columns))
			Console.WriteLine(string.Concat(row.Select(name => name.PadRight(width))).TrimEnd());
		caretRow = 0;
	}

	string IndentationOfLine()
	{
		int start = LineStart(caret), end = start;
		while (end < caret && text[end] == ' ')
			end++;
		return new string(' ', end - start + (caret > 0 && text[caret - 1] == '{' ? Indent : 0));
	}

	int LineStart(int position)
	{
		while (position > 0 && text[position - 1] != '\n')
			position--;
		return position;
	}

	int LineEnd(int position)
	{
		while (position < text.Length && text[position] != '\n')
			position++;
		return position;
	}

	/// <summary>Draws the entry again from its first row, and puts the cursor at the caret.</summary>
	void Draw()
	{
		int width = Math.Max(4, Console.WindowWidth), row = 0, column = FirstPrompt.Length;
		var output = new StringBuilder("\e[?25l");
		if (caretRow > 0)
			output.Append($"\e[{caretRow}A");
		output.Append("\r\e[J").Append(FirstPrompt);
		int atRow = 0, atColumn = column;
		for (int i = 0; ; i++) {
			if (i == caret)
				(atRow, atColumn) = (row, column);
			if (i == text.Length)
				break;
			char c = text[i];
			if (c == '\n') {
				output.Append("\r\n").Append(NextPrompt);
				(row, column) = (row + 1, NextPrompt.Length);
				continue;
			}
			int columns = c == '\t' ? Indent : ConsoleScreen.WidthOf(c);
			if (column + columns >= width) { // Never into the last column, where terminals differ.
				output.Append("\r\n");
				(row, column) = (row + 1, 0);
				if (i == caret)
					(atRow, atColumn) = (row, column);
			}
			output.Append(c == '\t' ? new string(' ', Indent) : c.ToString());
			column += columns;
		}
		if (row > atRow)
			output.Append($"\e[{row - atRow}A");
		output.Append('\r');
		if (atColumn > 0)
			output.Append($"\e[{atColumn}C");
		Console.Write(output.Append("\e[?25h"));
		caretRow = atRow;
	}
}
