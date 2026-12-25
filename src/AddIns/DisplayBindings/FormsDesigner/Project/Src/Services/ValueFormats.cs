#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace ICSharpCode.FormsDesigner.Services
{
	internal enum FormatKind { None, Number, Currency, DateTime, Scientific, Custom }

	/// <summary>A FormatString as its dialog shows it: a kind with its decimal places, a standard date, or any other text.</summary>
	internal static class ValueFormats
	{
		/// <summary>The standard formats of a date or a time, in the order in which Visual Studio lists them.</summary>
		public static readonly IReadOnlyList<string> Dates = new[] { "d", "D", "f", "F", "g", "G", "t", "T", "M", "Y" };

		public static (FormatKind Kind, int Decimals) Read(string format)
		{
			if (format.Length == 0) return (FormatKind.None, 2);
			if (Dates.Contains(format)) return (FormatKind.DateTime, 2);
			// Without a number of places the culture gives it, which a box for the places cannot say.
			var kind = char.ToUpperInvariant(format[0]) switch { 'N' => FormatKind.Number, 'C' => FormatKind.Currency, 'E' => FormatKind.Scientific, _ => FormatKind.Custom };
			return kind != FormatKind.Custom && format.Length is 2 or 3 && int.TryParse(format.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var decimals)
				? (kind, decimals) : (FormatKind.Custom, 2);
		}

		public static string Write(FormatKind kind, int decimals, string date, string custom) => kind switch {
			FormatKind.Number => "N" + decimals.ToString(CultureInfo.InvariantCulture),
			FormatKind.Currency => "C" + decimals.ToString(CultureInfo.InvariantCulture),
			FormatKind.Scientific => "E" + decimals.ToString(CultureInfo.InvariantCulture),
			FormatKind.DateTime => date,
			FormatKind.Custom => custom,
			_ => ""
		};

		/// <summary>A number or a date in this format, or null when the format is not valid.</summary>
		public static string? Sample(string format, CultureInfo culture)
		{
			var (kind, _) = Read(format);
			try {
				return kind == FormatKind.DateTime || kind == FormatKind.Custom && IsDate(format)
					? new DateTime(2026, 3, 9, 14, 5, 7).ToString(format, culture) : (-1234.5).ToString(format, culture);
			} catch (FormatException) {
				return null;
			}
		}

		/// <summary>A custom format is for a number when it has a digit place, or begins as a standard one does.</summary>
		static bool IsDate(string format) => format.IndexOfAny(new[] { '0', '#', '%' }) < 0
			&& !(char.IsLetter(format[0]) && (format.Length == 1 || format.Skip(1).All(char.IsAsciiDigit)));

		/// <summary>What a MaskedTextBox with this mask shows for the typed text, or null when the mask is not valid.</summary>
		public static string? Masked(string mask, string typed, CultureInfo culture)
		{
			if (mask.Length == 0) return typed;
			try {
				var provider = new MaskedTextProvider(mask, culture);
				// Like the control, which takes one character after the other and leaves out what does not fit.
				var position = 0;
				foreach (var character in typed)
					if (provider.InsertAt(character, Math.Min(position, provider.Length), out var at, out var hint) && hint >= 0) position = at + 1;
				return provider.ToDisplayString();
			} catch (ArgumentException) {
				return null;
			}
		}
	}
}
