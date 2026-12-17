using System;
using System.Linq;
using System.Text;

namespace OpenDevelop.Chat.Sessions;

public static class ChatCommandLine
{
	public static string Format(ChatSessionLaunchInfo launchInfo)
	{
		ArgumentNullException.ThrowIfNull(launchInfo);
		var command = new StringBuilder(Quote(launchInfo.Executable));
		foreach (var argument in launchInfo.Arguments ?? Array.Empty<string>())
			command.Append(' ').Append(Quote(argument));
		return command.ToString();
	}

	static string Quote(string value)
	{
		value ??= string.Empty;
		if (value.Length == 0)
			return "\"\"";
		if (!value.Any(character => char.IsWhiteSpace(character) || character is '"' or '\\'))
			return value;
		return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
	}
}
