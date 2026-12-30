#nullable enable
using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>What an edit did in the code of the design besides its change in the code of the user. Undo in the code editor takes both back.</summary>
	interface IDesignCodeStep
	{
		/// <summary>The text without the change, also when it was changed otherwise since; null when that is not possible.</summary>
		string? Revert(string text);
		string? Apply(string text);
	}

	/// <summary>The line that an edit added to connect an event with its new handler, such as "button1.Click += button1_Click;".</summary>
	/// <param name="Previous">The line above it.</param>
	sealed record HandlerLine(string Line, string Previous) : IDesignCodeStep
	{
		static bool IsHookup(string line) => Regex.IsMatch(line, @"^(?:[\w.@]+ \+= .+;|AddHandler .+)$", RegexOptions.CultureInvariant);

		/// <summary>The line that <paramref name="after"/> has more than <paramref name="before"/>, perhaps with the comment above the lines
		/// of its control. Null when the texts differ in something else.</summary>
		public static HandlerLine? Find(string before, string after)
		{
			var old = before.Split('\n').Select(line => line.Trim()).ToArray();
			var now = after.Split('\n').Select(line => line.Trim()).ToArray();
			var added = now.Length - old.Length;
			if (added <= 0)
				return null;
			var start = 0;
			while (start < old.Length && old[start] == now[start])
				start++;
			if (start == 0 || !old.AsSpan(start).SequenceEqual(now.AsSpan(start + added)))
				return null;
			var code = Enumerable.Range(start, added).Where(index => !now[index].StartsWith("//") && !now[index].StartsWith('\'')).ToArray();
			return code.Length == 1 && IsHookup(now[code[0]]) ? new HandlerLine(now[code[0]], now[code[0] - 1]) : null;
		}

		public string? Revert(string text)
			=> Place(text, Line) is var (start, end) ? text.Remove(start, end - start) : null;

		public string? Apply(string text)
		{
			if (Place(text, Line) != null || Place(text, Previous) is not var (start, end) || end == text.Length)
				return null;
			var above = text[start..end];
			return text.Insert(end, above[..^above.TrimStart().Length] + Line + (above.EndsWith("\r\n") ? "\r\n" : "\n"));
		}

		/// <summary>From the start of the line to that of the next one; null when the text has it not at all or more than once.</summary>
		static (int Start, int End)? Place(string text, string line)
		{
			(int, int)? found = null;
			for (int start = 0, end; start < text.Length; start = end) {
				end = text.IndexOf('\n', start) + 1;
				if (end == 0)
					end = text.Length;
				if (!text.AsSpan(start, end - start).Trim().SequenceEqual(line))
					continue;
				if (found != null)
					return null;
				found = (start, end);
			}
			return found;
		}
	}

	/// <summary>The new name that an edit of the design gave to a control, in the code of the design.</summary>
	sealed record ControlRename(string OldName, string NewName) : IDesignCodeStep
	{
		static readonly Regex Word = new(@"\w+", RegexOptions.CultureInvariant);

		/// <summary>The rename that made <paramref name="after"/> from <paramref name="before"/>, or null when they differ in something else,
		/// such as the names of resources: those are in another file.</summary>
		public static ControlRename? Find(string before, string after)
		{
			var old = Word.Match(before);
			var now = Word.Match(after);
			while (old.Success && now.Success && old.Value == now.Value) {
				old = old.NextMatch();
				now = now.NextMatch();
			}
			if (!old.Success || !now.Success)
				return null;
			var rename = new ControlRename(old.Value, now.Value);
			return rename.Apply(before) == after ? rename : null;
		}

		/// <summary>The text with the old name again, also when it was changed otherwise since; null when that name is in use now.</summary>
		public string? Revert(string text) => Replace(text, NewName, OldName);

		public string? Apply(string text) => Replace(text, OldName, NewName);

		static string? Replace(string text, string from, string to)
		{
			bool inUse = false;
			// A name in a string is a text of the user, such as the Text of the control, unless it is the control's Name. After another
			// dot than that of this or Me it is a member of something else.
			var result = Regex.Replace(text, """(?<name>\.Name = ")(?<word>\w+)(?=")|"(?:[^"\\\r\n]|\\.)*"|(?<name>(?<![\w.])(?:(?:this|Me)\.)?)(?<word>\w+)""", use => {
				var word = use.Groups["word"].Value;
				inUse |= word == to;
				return use.Groups["word"].Success && word == from ? use.Groups["name"].Value + to : use.Value;
			}, RegexOptions.CultureInvariant);
			return inUse ? null : result;
		}
	}
}
