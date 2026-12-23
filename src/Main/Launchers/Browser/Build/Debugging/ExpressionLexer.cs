using System.Globalization;
using System.Text;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

sealed class EvaluationException(string message) : Exception(message);

enum TokenKind { Name, Literal, Operator, End }

/// <param name="Literal">The value of a literal; an <see cref="InterpolatedText"/> for $"…".</param>
readonly record struct Token(TokenKind Kind, string Text, object? Literal, int Start, int End)
{
	public bool IsName(string name) => Kind == TokenKind.Name && Text == name;
	public bool IsOperator(string text) => Kind == TokenKind.Operator && Text == text;
	public bool IsOperator(params ReadOnlySpan<string> texts) => Kind == TokenKind.Operator && texts.Contains(Text);
}

sealed record InterpolatedText(string Text);

/// <summary>The words of a C# expression.</summary>
sealed class ExpressionLexer
{
	/// <summary>Longer ones first. `>>` is two words, as it may end two lists of type arguments.</summary>
	static readonly string[] operators = [
		"??=", "<<=", ">>=", "?.", "??", "=>", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<",
	];

	readonly string text;
	int position;

	public ExpressionLexer(string text)
	{
		this.text = text;
		Next();
	}

	/// <summary>Set it to an earlier one to go back there.</summary>
	public Token Current { get; set; }

	/// <summary>The character right behind the current word, or '\0'.</summary>
	public char Following => CharacterAt(Current.End);

	char CharacterAt(int index) => index < text.Length ? text[index] : '\0';

	static EvaluationException NoEnd(string what) => new($"The {what} has no end.");

	public void Next()
	{
		position = Current.End;
		while (char.IsWhiteSpace(CharacterAt(position)))
			position++;
		int start = position;
		(TokenKind kind, object? literal) = Read();
		string word = text[start..position];
		Current = new Token(kind, kind == TokenKind.Name ? word.TrimStart('@') : word, literal, start, position);
	}

	(TokenKind Kind, object? Literal) Read()
	{
		char first = CharacterAt(position), second = CharacterAt(position + 1);
		if (position >= text.Length)
			return (TokenKind.End, null);
		if (first == '"')
			return (TokenKind.Literal, ReadText(isInterpolated: false));
		if (first == '$' && second == '"') {
			position++;
			return (TokenKind.Literal, new InterpolatedText(ReadText(isInterpolated: true)));
		}
		if (first == '@' && second == '"')
			return (TokenKind.Literal, ReadVerbatimText());
		if (first == '\'') {
			position++;
			char character = ReadCharacter();
			if (CharacterAt(position++) != '\'')
				throw NoEnd("character");
			return (TokenKind.Literal, character);
		}
		if (char.IsAsciiDigit(first) || first == '.' && char.IsAsciiDigit(second))
			return (TokenKind.Literal, ReadNumber());
		if (char.IsLetter(first) || first is '_' or '@' or '$') { // $exception
			do
				position++;
			while (char.IsLetterOrDigit(CharacterAt(position)) || CharacterAt(position) == '_');
			return (TokenKind.Name, null);
		}
		position += operators.FirstOrDefault(IsHere)?.Length ?? 1;
		return (TokenKind.Operator, null);
	}

	bool IsHere(string candidate)
		=> string.CompareOrdinal(text, position, candidate, 0, candidate.Length) == 0
			&& !(candidate == "?." && char.IsAsciiDigit(CharacterAt(position + 2))); // a ?.5 : 1

	/// <param name="isInterpolated">Quotation marks may stand between braces.</param>
	string ReadText(bool isInterpolated)
	{
		var result = new StringBuilder();
		int depth = 0;
		position++;
		while (position < text.Length) {
			char character = text[position];
			if (character == '"' && depth == 0) {
				position++;
				return result.ToString();
			}
			if (isInterpolated)
				depth += character switch { '{' => 1, '}' => -1, _ => 0 };
			result.Append(ReadCharacter());
		}
		throw NoEnd("text");
	}

	string ReadVerbatimText()
	{
		var result = new StringBuilder();
		for (position += 2; position < text.Length; position++) {
			if (text[position] == '"' && CharacterAt(++position) != '"')
				return result.ToString();
			result.Append(text[position]);
		}
		throw NoEnd("text");
	}

	char ReadCharacter()
	{
		if (position >= text.Length)
			throw NoEnd("text");
		char character = text[position++];
		if (character != '\\' || position >= text.Length)
			return character;
		character = text[position++];
		if (character is 'u' or 'x' && position + 4 <= text.Length
			&& ushort.TryParse(text.AsSpan(position, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code)) {
			position += 4;
			return (char)code;
		}
		return character switch {
			'n' => '\n',
			't' => '\t',
			'r' => '\r',
			'0' => '\0',
			'a' => '\a',
			'b' => '\b',
			'f' => '\f',
			'v' => '\v',
			'e' => '\e',
			_ => character,
		};
	}

	object ReadNumber()
	{
		int start = position, radix = char.ToLowerInvariant(CharacterAt(position + 1)) switch { 'x' => 16, 'b' => 2, _ => 10 };
		bool isReal = false;
		if (text[position] == '0' && radix != 10) {
			start = position += 2;
			while (char.IsAsciiHexDigit(CharacterAt(position)) || CharacterAt(position) == '_')
				position++;
		} else {
			radix = 10;
			for (; ; position++) {
				char character = CharacterAt(position);
				bool isPartOfReal = character is 'e' or 'E' || character == '.' && char.IsAsciiDigit(CharacterAt(position + 1))
					|| character is '+' or '-' && text[position - 1] is 'e' or 'E';
				if (!isPartOfReal && !char.IsAsciiDigit(character) && character != '_')
					break;
				isReal |= isPartOfReal;
			}
		}
		string digits = text[start..position].Replace("_", "");
		int end = position;
		while (char.ToLowerInvariant(CharacterAt(position)) is 'u' or 'l' or 'f' or 'd' or 'm')
			position++;
		string suffix = text[end..position].ToLowerInvariant();
		try {
			return MakeNumber(digits, suffix, isReal, radix);
		} catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) {
			throw new EvaluationException($"'{digits}{suffix}' is not a number.");
		}
	}

	static object MakeNumber(string digits, string suffix, bool isReal, int radix)
	{
		CultureInfo culture = CultureInfo.InvariantCulture;
		if (suffix == "m")
			return decimal.Parse(digits, NumberStyles.Float, culture);
		if (suffix == "f")
			return float.Parse(digits, culture);
		if (suffix == "d" || isReal)
			return double.Parse(digits, culture);
		ulong number = Convert.ToUInt64(digits, radix);
		return (suffix, number) switch {
			("ul" or "lu", _) => number,
			("u", <= uint.MaxValue) => (uint)number,
			("u", _) => number,
			("l", <= long.MaxValue) => (long)number,
			(_, <= int.MaxValue) => (int)number,
			(_, <= uint.MaxValue) => (uint)number,
			(_, <= long.MaxValue) => (long)number,
			_ => number,
		};
	}
}
