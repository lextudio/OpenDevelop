// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>Whether a text can be written in an installed font. LibreWPF's text engine throws while it lays out text in some fonts (on
/// macOS 14 of the system's Noto families, such as "Noto Sans Avestan"), which in a list of fonts would be an unhandled
/// exception of the IDE.</summary>
public static class FontSamples
{
	static readonly ConcurrentDictionary<(string, FontWeight, FontStyle, string), bool> known = new();

	public static bool CanWrite(string text, string family, FontWeight weight, FontStyle style)
		=> known.GetOrAdd((family, weight, style, text), static key => {
			var (family, weight, style, text) = key;
			try {
				var written = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
					new Typeface(new FontFamily(family), style, weight, FontStretches.Normal), 12, Brushes.Black, 1);
				return double.IsFinite(written.Width);
			} catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException) {
				return false;
			}
		});

	/// <summary>Turns a family's name into the family that writes it; the surrounding font writes a name its own font cannot.</summary>
	public static IValueConverter NameToFamily { get; } = new NameToFamilyConverter();

	sealed class NameToFamilyConverter : IValueConverter
	{
		public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
			=> value is string { Length: > 0 } name && CanWrite(name, name, FontWeights.Normal, FontStyles.Normal) ? new FontFamily(name) : DependencyProperty.UnsetValue;

		public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
	}
}
