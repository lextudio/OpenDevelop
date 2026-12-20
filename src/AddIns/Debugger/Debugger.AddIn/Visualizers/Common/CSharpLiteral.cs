// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Globalization;
using System.Text;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>The text of a string value as the debugger shows it: a quoted C# literal ("a\"b"), as SharpDbg formats strings.</summary>
	public static class CSharpLiteral
	{
		/// <summary>The string a quoted C# literal stands for; any other value unchanged.</summary>
		public static string Unquote(string value)
		{
			if (value == null || value.Length < 2 || value[0] != '"' || value[value.Length - 1] != '"')
				return value;
			var text = new StringBuilder(value.Length);
			for (int i = 1; i < value.Length - 1; i++) {
				char c = value[i];
				if (c != '\\' || i + 1 >= value.Length - 1) {
					text.Append(c);
					continue;
				}
				char escape = value[++i];
				switch (escape) {
					case 'n': text.Append('\n'); break;
					case 'r': text.Append('\r'); break;
					case 't': text.Append('\t'); break;
					case '0': text.Append('\0'); break;
					case 'a': text.Append('\a'); break;
					case 'b': text.Append('\b'); break;
					case 'f': text.Append('\f'); break;
					case 'v': text.Append('\v'); break;
					case 'u' when TryHex(value, i + 1, 4, out int u):
						text.Append((char)u);
						i += 4;
						break;
					case 'U' when TryHex(value, i + 1, 8, out int codePoint) && codePoint <= 0x10FFFF:
						text.Append(char.ConvertFromUtf32(codePoint));
						i += 8;
						break;
					default: text.Append(escape); break; // \" \\ \'
				}
			}
			return text.ToString();
		}

		static bool TryHex(string value, int start, int length, out int result)
		{
			result = 0;
			return start + length <= value.Length - 1
				&& int.TryParse(value.AsSpan(start, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result);
		}
	}
}
