using System;
using System.Globalization;
using System.Windows.Data;

namespace ICSharpCode.Translations;

/// <summary>The name of an entry, such as "Dialog.NewProject.Browse", which a line may end in after a dot and not in the middle of a word.</summary>
public sealed class NameConverter : IValueConverter
{
	public static NameConverter Instance { get; } = new();

	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string)?.Replace(".", ".\u200B");
	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
