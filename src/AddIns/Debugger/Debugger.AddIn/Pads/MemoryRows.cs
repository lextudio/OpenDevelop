// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>A line of the Memory window: 16 bytes, or as many as could be read.</summary>
	public sealed class MemoryRow
	{
		public const int Length = 16;

		public ulong Start { get; init; }
		public byte[] Bytes { get; init; }

		/// <summary>The bytes are not what they were when the program last stopped.</summary>
		public bool IsChanged { get; init; }

		public string Address => "0x" + Start.ToString("X" + IntPtr.Size * 2, CultureInfo.InvariantCulture);
		public string Text => new string(Bytes.Select(b => b is >= 0x20 and < 0x7F ? (char)b : '.').ToArray());

		/// <summary>The bytes as the user sees and edits them.</summary>
		public string Hex {
			get => Format(Bytes);
			// The grid writes here when an edit ends; MemoryPadViewModel sends it to the program and reads the row again.
			set => Edited = value;
		}

		public string Edited { get; set; }

		public static string Format(byte[] bytes)
		{
			var text = new StringBuilder();
			for (int i = 0; i < bytes.Length; i++)
				text.Append(i == 0 ? "" : i % 8 == 0 ? "  " : " ").Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
			return text.ToString();
		}

		/// <summary>The rows from <paramref name="start"/> on. <paramref name="previous"/> are the rows shown before.</summary>
		public static IReadOnlyList<MemoryRow> Create(ulong start, byte[] data, IReadOnlyList<MemoryRow> previous)
		{
			var before = previous.ToDictionary(r => r.Start, r => r.Bytes);
			return data.Chunk(Length).Select((bytes, i) => {
				ulong address = unchecked(start + (ulong)(i * Length));
				return new MemoryRow { Start = address, Bytes = bytes, IsChanged = before.TryGetValue(address, out var old) && !old.AsSpan().SequenceEqual(bytes) };
			}).ToList();
		}

		/// <summary>
		/// The bytes the user entered; null unless they are as many as the row has, so a digit too few cannot move the bytes after it.
		/// </summary>
		public static byte[] Parse(string text, int length)
		{
			string digits = string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c)));
			return digits.Length == length * 2 && digits.All(char.IsAsciiHexDigit) ? Convert.FromHexString(digits) : null;
		}

		/// <summary>An address typed as such, rather than an expression.</summary>
		public static bool IsAddress(string text)
			=> text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);
	}
}
