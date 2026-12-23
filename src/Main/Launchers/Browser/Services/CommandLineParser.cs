using System.Text;

namespace OpenDevelop.Launchers.Browser;

/// <param name="Next">What stands after it: ;, &amp;&amp; or ||.</param>
/// <param name="OutputFile">The file after &gt; or &gt;&gt;.</param>
sealed record ParsedCommand(IReadOnlyList<string> Words, string Next, string? OutputFile, bool Appends);

/// <summary>Splits a line into commands: quotes, $NAME, ~, * and ?, comments, &gt; and &gt;&gt;. There are no pipes, no input files and no background.</summary>
/// <param name="variable">The value of $NAME; the name can be ?.</param>
/// <param name="expand">The files for a word with * or ?, or none.</param>
sealed class CommandLineParser(string line, Func<string, string?> variable, Func<string, IReadOnlyList<string>> expand)
{
	readonly StringBuilder word = new();
	List<string> words = [];
	ParsedCommand? finished;
	string? outputFile;
	bool hasWord, hasWildcard, expectsFile, appends;
	int position;

	/// <summary>Throws <see cref="FormatException"/> with a text for the user when the line cannot be read.</summary>
	public static void Check(string line)
	{
		foreach (ParsedCommand _ in new CommandLineParser(line, _ => "", _ => []).Parse()) { }
	}

	/// <summary>Reads each command only when it is asked for: its variables and files are those that the commands before it left.</summary>
	public IEnumerable<ParsedCommand> Parse()
	{
		for (; position < line.Length; position++) {
			char c = line[position];
			char next = position + 1 < line.Length ? line[position + 1] : '\0';
			switch (c) {
				case '\'':
					ReadSingleQuotes();
					break;
				case '"':
					ReadDoubleQuotes();
					break;
				case '\\' when next != '\0':
					position++;
					Append(next);
					break;
				case '$':
					ReadVariable();
					hasWord |= word.Length > 0;
					break;
				case '~' when !hasWord && next is '\0' or '/' or ' ' or ';':
					word.Append(CommandLine.Home);
					hasWord = true;
					break;
				case '#' when !hasWord:
					position = line.Length;
					break;
				case ';':
					EndCommand(";");
					break;
				case '&' or '|' when next == c:
					position++;
					EndCommand(new string(c, 2));
					break;
				case '&' or '|' or '<':
					throw new FormatException($"This command line has no {c}.");
				case '>':
					EndWord();
					expectsFile = true;
					appends = next == '>';
					if (appends)
						position++;
					break;
				case var _ when char.IsWhiteSpace(c):
					EndWord();
					break;
				default:
					Append(c);
					hasWildcard |= c is '*' or '?';
					break;
			}
			if (finished != null) {
				yield return finished;
				finished = null;
			}
		}
		EndCommand(";");
		yield return finished!;
	}

	void Append(char c)
	{
		word.Append(c);
		hasWord = true;
	}

	void ReadSingleQuotes()
	{
		int end = line.IndexOf('\'', position + 1);
		if (end < 0)
			throw new FormatException("A closing ' is missing.");
		word.Append(line, position + 1, end - position - 1);
		hasWord = true;
		position = end;
	}

	void ReadDoubleQuotes()
	{
		hasWord = true;
		for (position++; position < line.Length; position++) {
			char c = line[position];
			if (c == '"')
				return;
			if (c == '\\' && position + 1 < line.Length && line[position + 1] is '"' or '\\' or '$')
				word.Append(line[++position]);
			else if (c == '$')
				ReadVariable();
			else
				word.Append(c);
		}
		throw new FormatException("A closing \" is missing.");
	}

	/// <summary>Leaves the position on the name's last character.</summary>
	void ReadVariable()
	{
		int start = position + 1, end = start;
		while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '_'))
			end++;
		if (end == start && end < line.Length && line[end] == '?')
			end++;
		word.Append(end == start ? "$" : variable(line[start..end]));
		position = end - 1;
	}

	void EndWord()
	{
		if (!hasWord)
			return;
		string text = word.ToString();
		if (expectsFile)
			outputFile = text;
		else if (hasWildcard && expand(text) is { Count: > 0 } files)
			words.AddRange(files);
		else
			words.Add(text);
		word.Clear();
		hasWord = hasWildcard = expectsFile = false;
	}

	void EndCommand(string next)
	{
		EndWord();
		if (expectsFile)
			throw new FormatException("A file name is missing after >.");
		finished = new ParsedCommand(words, next, outputFile, appends);
		words = [];
		outputFile = null;
		appends = false;
	}
}
