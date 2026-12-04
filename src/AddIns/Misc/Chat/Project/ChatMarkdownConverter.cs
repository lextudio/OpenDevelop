using System;
using System.Globalization;
using System.Windows.Data;
using OpenDevelop.Chat.Rendering;

namespace OpenDevelop.Chat.Views;

public sealed class ChatMarkdownConverter : IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		=> ChatMarkdownRenderer.Render(value as string);

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
		=> throw new NotSupportedException();
}
