using System.Text;

namespace OpenDevelop.EditorConfigResolver;

/// <summary>
/// The text that goes to disk when a document with <c>trim_trailing_whitespace</c> and/or <c>insert_final_newline</c> is saved.
/// It is applied to the serialized text only: the open document, its undo stack and its dirty state are not touched.
/// Line terminators that are already in the text are never changed; an empty document stays empty.
/// </summary>
public static class EditorConfigSaveTransform
{
    /// <param name="trimTrailingWhitespace">true removes spaces and tabs at the end of every line; null and false leave them.</param>
    /// <param name="insertFinalNewline">true ends a non-empty text with a line terminator, false removes every trailing one; null leaves the end alone.</param>
    /// <param name="endOfLine">The terminator to add when the text has none to copy; the platform's when also null.</param>
    public static string Apply(string text, bool? trimTrailingWhitespace, bool? insertFinalNewline, EditorConfigEndOfLine? endOfLine)
    {
        if (text.Length == 0) return text;
        if (trimTrailingWhitespace == true) text = TrimLines(text);
        if (text.Length == 0) return text; // only whitespace was there

        if (insertFinalNewline == true)
        {
            if (!EndsWithTerminator(text)) text += TerminatorFor(text, endOfLine);
        }
        else if (insertFinalNewline == false)
        {
            var end = text.Length;
            while (end > 0 && text[end - 1] is '\r' or '\n') end--;
            if (end != text.Length) text = text[..end];
        }
        return text;
    }

    static bool EndsWithTerminator(string text) => text[^1] is '\r' or '\n';

    /// <summary>The first terminator in the text (so the file stays consistent), else the configured one, else the platform's.</summary>
    static string TerminatorFor(string text, EditorConfigEndOfLine? endOfLine)
    {
        var index = text.AsSpan().IndexOfAny('\r', '\n');
        if (index >= 0)
            return text[index] == '\n' ? "\n" : index + 1 < text.Length && text[index + 1] == '\n' ? "\r\n" : "\r";
        return endOfLine switch
        {
            EditorConfigEndOfLine.Lf => "\n",
            EditorConfigEndOfLine.CrLf => "\r\n",
            EditorConfigEndOfLine.Cr => "\r",
            _ => Environment.NewLine,
        };
    }

    static string TrimLines(string text)
    {
        StringBuilder? result = null;
        var copiedUpTo = 0;
        var lineStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\r' or '\n')) continue;
            // text[lineStart..i] is one line without its terminator; drop its trailing spaces and tabs.
            var contentEnd = i;
            while (contentEnd > lineStart && text[contentEnd - 1] is ' ' or '\t') contentEnd--;
            if (contentEnd != i)
            {
                result ??= new StringBuilder(text.Length);
                result.Append(text, copiedUpTo, contentEnd - copiedUpTo);
                copiedUpTo = i;
            }
            if (i < text.Length && text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            lineStart = i + 1;
        }
        if (result is null) return text;
        result.Append(text, copiedUpTo, text.Length - copiedUpTo);
        return result.ToString();
    }
}
