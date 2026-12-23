using System;
using System.Collections.Generic;
using OpenDevelop.Launchers.Browser;

/// <summary>Makes keys of what the host sends: a character, or the escape sequence of a terminal's key. Without a terminal it is the text of an input box.</summary>
static class KeyReader
{
	static readonly Queue<ConsoleKeyInfo> waiting = new();

	public static bool HasKey => waiting.Count > 0;

	public static ConsoleKeyInfo Read()
	{
		if (waiting.TryDequeue(out ConsoleKeyInfo key))
			return key;
		if (ConsoleHost.Read is not { } read)
			throw new InvalidOperationException("The program has no console that could be asked for a key.");
		string? text = read(true);
		if (!ConsoleHost.IsTerminal)
			return Character(string.IsNullOrEmpty(text) ? '\r' : text[0]);
		return Decode(text ?? "\x04");
	}

	/// <summary>The terminal's answer: ESC [ row ; column R. Keys that were pressed before stay for <see cref="Read"/>.</summary>
	public static (int Left, int Top) ReadCursorPosition()
	{
		while (ConsoleHost.Read!(true) is { } text) {
			if (text.StartsWith("\x1b[") && text.EndsWith('R') && text[2..^1].Split(';') is [var row, var column]
				&& int.TryParse(row, out int top) && int.TryParse(column, out int left))
				return (left - 1, top - 1);
			waiting.Enqueue(Decode(text));
		}
		return (0, 0);
	}

	static ConsoleKeyInfo Decode(string text)
	{
		bool isAlt = text.Length == 2 && text[0] == '\x1b';
		if (isAlt)
			text = text[1..];
		return text.Length > 2 && text[0] == '\x1b' ? DecodeSequence(text) : Character(text[0], isAlt, text.AsSpan(1));
	}

	/// <summary>ESC O letter, ESC [ letter, ESC [ 1 ; modifiers letter, ESC [ number ; modifiers ~</summary>
	static ConsoleKeyInfo DecodeSequence(string text)
	{
		string[] numbers = text[2..^1].Split(';');
		int modifiers = numbers.Length > 1 && int.TryParse(numbers[1], out int number) ? number - 1 : 0;
		ConsoleKey key = text[^1] switch {
			'A' => ConsoleKey.UpArrow,
			'B' => ConsoleKey.DownArrow,
			'C' => ConsoleKey.RightArrow,
			'D' => ConsoleKey.LeftArrow,
			'H' => ConsoleKey.Home,
			'F' => ConsoleKey.End,
			'Z' => ConsoleKey.Tab,
			>= 'P' and <= 'S' and var letter => ConsoleKey.F1 + (letter - 'P'),
			'~' => numbers[0] switch {
				"2" => ConsoleKey.Insert,
				"3" => ConsoleKey.Delete,
				"5" => ConsoleKey.PageUp,
				"6" => ConsoleKey.PageDown,
				"15" => ConsoleKey.F5,
				"17" => ConsoleKey.F6,
				"18" => ConsoleKey.F7,
				"19" => ConsoleKey.F8,
				"20" => ConsoleKey.F9,
				"21" => ConsoleKey.F10,
				"23" => ConsoleKey.F11,
				"24" => ConsoleKey.F12,
				_ => ConsoleKey.None,
			},
			_ => ConsoleKey.None,
		};
		if (key == ConsoleKey.None) {
			// Any other sequence, such as the mouse's ESC [ < 0;12;5 M, arrives character by character, as on Linux.
			foreach (char character in text.AsSpan(1))
				waiting.Enqueue(Character(character));
			return Character('\x1b');
		}
		return new ConsoleKeyInfo(key == ConsoleKey.Tab ? '\t' : '\0', key, (modifiers & 1) != 0 || text[^1] == 'Z', (modifiers & 2) != 0, (modifiers & 4) != 0);
	}

	static ConsoleKeyInfo Character(char character, bool isAlt = false, ReadOnlySpan<char> rest = default)
	{
		foreach (char next in rest) // The other half of an emoji.
			waiting.Enqueue(new ConsoleKeyInfo(next, ConsoleKey.None, false, false, false));
		ConsoleKey? named = character switch {
			'\r' or '\n' => ConsoleKey.Enter,
			'\t' => ConsoleKey.Tab,
			'\x1b' => ConsoleKey.Escape,
			'\x7f' or '\b' => ConsoleKey.Backspace,
			' ' => ConsoleKey.Spacebar,
			_ => null,
		};
		if (named is { } key)
			return new ConsoleKeyInfo(character == '\x7f' ? '\b' : character == '\n' ? '\r' : character, key, false, isAlt, false);
		if (character is > '\0' and <= '\x1a')
			return new ConsoleKeyInfo(character, ConsoleKey.A + (character - 1), false, isAlt, true);
		return new ConsoleKeyInfo(character, char.IsAsciiLetterOrDigit(character) ? (ConsoleKey)char.ToUpperInvariant(character) : ConsoleKey.None,
			char.IsUpper(character), isAlt, false);
	}
}
