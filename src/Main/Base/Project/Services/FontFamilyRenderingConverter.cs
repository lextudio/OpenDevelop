using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>Keep the stored font choice separate from its built-in rendering fallback.</summary>
	public sealed class FontFamilyRenderingConverter : IValueConverter
	{
		public static readonly FontFamilyRenderingConverter Instance = new FontFamilyRenderingConverter();
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
			=> value is string family && !string.IsNullOrWhiteSpace(family)
				? new FontFamily(FontService.RenderingFamilyName(family)) : DependencyProperty.UnsetValue;
		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
	}
}
