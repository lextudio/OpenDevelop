using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Debugger.AddIn.TreeModel
{
	/// <summary>
	/// Writes the type names of the debug adapter, which are C#'s whatever the program is written in, as Visual Basic:
	/// <c>Dictionary&lt;string, int[]&gt;</c> is <c>Dictionary(Of String, Integer())</c>.
	/// </summary>
	public static class VisualBasicTypeName
	{
		static readonly Dictionary<string, string> Keywords = new() {
			["bool"] = "Boolean", ["byte"] = "Byte", ["sbyte"] = "SByte", ["char"] = "Char", ["short"] = "Short", ["ushort"] = "UShort",
			["int"] = "Integer", ["uint"] = "UInteger", ["long"] = "Long", ["ulong"] = "ULong", ["float"] = "Single", ["double"] = "Double",
			["decimal"] = "Decimal", ["string"] = "String", ["object"] = "Object", ["nint"] = "IntPtr", ["nuint"] = "UIntPtr"
		};

		// Whole words that are not a part of a longer name; and the brackets of an array, with or without its lengths.
		static readonly Regex Keyword = new(@"(?<![\w.@])(?:" + string.Join("|", Keywords.Keys) + @")(?![\w.])", RegexOptions.CultureInvariant);
		static readonly Regex Array = new(@"\[([\d, ]*)\]", RegexOptions.CultureInvariant);

		public static string From(string type)
		{
			if (string.IsNullOrEmpty(type))
				return type;
			type = Keyword.Replace(type, match => Keywords[match.Value]);
			type = Array.Replace(type, match => "(" + new string(',', match.Groups[1].Value.Count(c => c == ',')) + ")");
			var text = new StringBuilder(type.Length + 8);
			var isGeneric = new Stack<bool>();
			for (int i = 0; i < type.Length; i++) {
				char c = type[i];
				if (c == '<') {
					// Not the names that a compiler makes, such as <Main>d__0.
					isGeneric.Push(i > 0 && (char.IsLetterOrDigit(type[i - 1]) || type[i - 1] == '_'));
					text.Append(isGeneric.Peek() ? "(Of " : "<");
				} else if (c == '>' && isGeneric.Count > 0) {
					text.Append(isGeneric.Pop() ? ')' : '>');
				} else {
					text.Append(c);
				}
			}
			return text.ToString();
		}
	}
}