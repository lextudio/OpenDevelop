#nullable enable
using System;
using System.Text.RegularExpressions;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The new name that an edit of the design gave to a control, in the code of the design.</summary>
	sealed record ControlRename(string OldName, string NewName)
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
