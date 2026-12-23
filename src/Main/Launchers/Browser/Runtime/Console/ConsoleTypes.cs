namespace System;

public enum ConsoleColor
{
	Black, DarkBlue, DarkGreen, DarkCyan, DarkRed, DarkMagenta, DarkYellow, Gray,
	DarkGray, Blue, Green, Cyan, Red, Magenta, Yellow, White,
}

[Flags]
public enum ConsoleModifiers
{
	None = 0,
	Alt = 1,
	Shift = 2,
	Control = 4,
}

public enum ConsoleSpecialKey
{
	ControlC = 0,
	ControlBreak = 1,
}

public delegate void ConsoleCancelEventHandler(object? sender, ConsoleCancelEventArgs e);

public sealed class ConsoleCancelEventArgs : EventArgs
{
	internal ConsoleCancelEventArgs(ConsoleSpecialKey key) => SpecialKey = key;
	public bool Cancel { get; set; }
	public ConsoleSpecialKey SpecialKey { get; }
}

public readonly struct ConsoleKeyInfo : IEquatable<ConsoleKeyInfo>
{
	public ConsoleKeyInfo(char keyChar, ConsoleKey key, bool shift, bool alt, bool control)
	{
		if ((int)key is < 0 or > 255)
			throw new ArgumentOutOfRangeException(nameof(key));
		KeyChar = keyChar;
		Key = key;
		Modifiers = (shift ? ConsoleModifiers.Shift : 0) | (alt ? ConsoleModifiers.Alt : 0) | (control ? ConsoleModifiers.Control : 0);
	}

	public char KeyChar { get; }
	public ConsoleKey Key { get; }
	public ConsoleModifiers Modifiers { get; }

	public bool Equals(ConsoleKeyInfo other) => (KeyChar, Key, Modifiers) == (other.KeyChar, other.Key, other.Modifiers);
	public override bool Equals(object? value) => value is ConsoleKeyInfo other && Equals(other);
	public override int GetHashCode() => KeyChar | (int)Key << 16 | (int)Modifiers << 24;
	public static bool operator ==(ConsoleKeyInfo a, ConsoleKeyInfo b) => a.Equals(b);
	public static bool operator !=(ConsoleKeyInfo a, ConsoleKeyInfo b) => !a.Equals(b);
}
