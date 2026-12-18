using System.Text;

namespace OpenDevelop.Chat;

/// <summary>
/// The request an agent gets for an inline completion, and the insertion taken from its answer. The same for every
/// agent, so switching agents changes who answers, not what is asked.
/// </summary>
static class InlineCompletionPrompt
{
	/// <summary>How long one request may take before the editor gives up on it.</summary>
	internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

	/// <summary>The document's folder when it exists, else the current directory: where the agent runs.</summary>
	internal static string WorkingDirectory(string filePath)
	{
		string? directory = Path.GetDirectoryName(filePath);
		return !string.IsNullOrEmpty(directory) && Directory.Exists(directory) ? directory : Environment.CurrentDirectory;
	}

	/// <summary>Text before the caret sent as context.</summary>
	internal const int PrefixLength = 6000;

	/// <summary>Text after the caret sent as context.</summary>
	internal const int SuffixLength = 2000;

	/// <summary>The request: the file, the text around the caret with a marker, and the reply format.</summary>
	internal static string Build(string filePath, string text, int position)
	{
		int start = Math.Max(0, position - PrefixLength);
		int end = Math.Min(text.Length, position + SuffixLength);
		// The same request on every OS: lines end with \n, not Environment.NewLine.
		var prompt = new StringBuilder();
		prompt.Append("You are an inline code completion engine. Complete the code at <CURSOR>: the rest of the line, or several lines when the code there clearly continues (for example a method body).\n");
		prompt.Append("Reply with ONLY the text to insert at <CURSOR>: no code fences, no explanation, and do not repeat text that is already before or after the cursor. Do not run commands or read files.\n");
		prompt.Append("File: ").Append(Path.GetFileName(filePath)).Append('\n');
		prompt.Append("---\n");
		prompt.Append(text, start, position - start);
		prompt.Append("<CURSOR>");
		prompt.Append(text, position, end - position);
		return prompt.ToString();
	}

	/// <summary>The insertion from the agent's answer: code fences removed; null when nothing is left.</summary>
	internal static string? CleanAnswer(string answer)
	{
		if (string.IsNullOrWhiteSpace(answer))
			return null;
		string text = answer.Replace("\r\n", "\n");
		string trimmed = text.Trim();
		if (trimmed.StartsWith("```", StringComparison.Ordinal)) {
			int firstLine = trimmed.IndexOf('\n');
			int closing = trimmed.LastIndexOf("```", StringComparison.Ordinal);
			text = firstLine >= 0 && closing > firstLine ? trimmed.Substring(firstLine + 1, closing - firstLine - 1) : string.Empty;
		}
		text = text.Replace("<CURSOR>", string.Empty).TrimEnd('\n', ' ', '\t');
		return text.Length == 0 ? null : text;
	}
}
