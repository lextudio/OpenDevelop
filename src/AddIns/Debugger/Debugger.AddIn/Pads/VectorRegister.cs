// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>A vector register's value, which says little in hexadecimal, as the numbers it may be.</summary>
	public static class VectorRegister
	{
		/// <summary>The value (0x and 32 digits) as doubles, floats and integers, the lowest first; null for a value of another size.</summary>
		public static string Describe(string value)
		{
			if (value is not { Length: 34 } || !value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
				|| !UInt128.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
				return null;
			var bytes = new byte[16];
			BinaryPrimitives.WriteUInt128LittleEndian(bytes, bits);
			string Row(string type, int size, Func<int, IFormattable> read) =>
				type + ": " + string.Join(", ", Enumerable.Range(0, bytes.Length / size).Select(i => read(i * size).ToString(null, CultureInfo.InvariantCulture)));
			return string.Join("\n",
				Row("double", 8, i => BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(i))),
				Row("float", 4, i => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i))),
				Row("long", 8, i => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(i))),
				Row("int", 4, i => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i))));
		}
	}
}
