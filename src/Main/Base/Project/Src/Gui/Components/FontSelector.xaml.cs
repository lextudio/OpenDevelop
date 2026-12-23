// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>
	/// Interaction logic for FontSelector.xaml
	/// </summary>
	public partial class FontSelector : UserControl, INotifyPropertyChanged
	{
		static readonly int[] fontSizes;
		
		static FontSelector()
		{
			fontSizes = Enumerable.Range(6, 19).ToArray();
		}
		
		public FontSelector()
		{
			DataContext = Fonts.SystemFontFamilies
				.Where(ff => ff != null && ff.Source != null)
				.OrderBy(ff => ff.Source)
				.Select(ff => new FontFamilyInfo(ff))
				.ToArray();
			InitializeComponent();
			// Each font shown is loaded, to tell whether it is monospaced, so the open list creates only those in view.
			ICSharpCode.SharpDevelop.Designer.Presentation.LongDropDown.Prepare(fontList);
		}
		
		/// <summary>How many fonts all selectors together have measured so far.</summary>
		public static int MeasuredFontCount => FontFamilyInfo.MeasuredCount;

		public static int[] FontSizes {
			get {
				return fontSizes;
			}
		}
		
		FontFamily selectedFontFamily;
		
		public FontFamily SelectedFontFamily {
			get { return selectedFontFamily; }
			set {
				if (selectedFontFamily != value) {
					selectedFontFamily = value;
					OnPropertyChanged("SelectedFontName");
					OnPropertyChanged();
				}
			}
		}
		
		public string SelectedFontName {
			get { return selectedFontFamily == null ? null : selectedFontFamily.Source; }
			set {
				if (selectedFontFamily == null || selectedFontFamily.Source != value) {
					selectedFontFamily = new FontFamily(value);
					OnPropertyChanged();
					OnPropertyChanged("SelectedFontFamily");
				}
			}
		}
		
		int selectedFontSize;
		
		public int SelectedFontSize {
			get { return selectedFontSize; }
			set {
				if (selectedFontSize != value) {
					selectedFontSize = value;
					OnPropertyChanged();
				}
			}
		}
		
		public event PropertyChangedEventHandler PropertyChanged;
		
		protected virtual void OnPropertyChanged([CallerMemberName] string property = null)
		{
			if (PropertyChanged != null) {
				PropertyChanged(this, new PropertyChangedEventArgs(property));
			}
		}
		
		class FontFamilyInfo : INotifyPropertyChanged
		{
			public FontFamilyInfo(FontFamily fontFamily)
			{
				if (fontFamily == null)
					throw new ArgumentNullException("fontFamily");
				this.FontFamily = fontFamily;
			}
			
			async void DetectMonospaced()
			{
				var window = Application.Current != null ? Application.Current.MainWindow : null;
				double pixelsPerDip = window != null ? VisualTreeHelper.GetDpi(window).PixelsPerDip : 1.0;
				try {
					this.IsMonospaced = await monospaced.GetOrAdd(FontName, _ => MeasureAsync(this.FontFamily, pixelsPerDip));
				} catch (Exception ex) {
					// A font the text engine cannot measure (a broken or bitmap-only file) is just not shown as monospaced.
					ICSharpCode.Core.LoggingService.Debug("Cannot measure the font " + FontName + ": " + ex.Message);
				}
			}

			// Measuring loads the font, and all fonts of a system together take gigabytes: only a font the list shows is
			// measured, once for all selectors, and one after another.
			static readonly ConcurrentDictionary<string, Task<bool>> monospaced = new ConcurrentDictionary<string, Task<bool>>();
			internal static int MeasuredCount => monospaced.Count;
			static readonly SemaphoreSlim measuring = new SemaphoreSlim(1);

			static async Task<bool> MeasureAsync(FontFamily fontFamily, double pixelsPerDip)
			{
				await measuring.WaitAsync().ConfigureAwait(false);
				try {
					return await Task.Run(() => DetectMonospaced(fontFamily, pixelsPerDip)).ConfigureAwait(false);
				} finally {
					measuring.Release();
				}
			}

			static bool DetectMonospaced(FontFamily fontFamily, double pixelsPerDip)
			{
				var tf = fontFamily.GetTypefaces().FirstOrDefault(t => t.Style == FontStyles.Normal);
				if (tf == null)
					return false;
				// determine if the length of i == m because I see no other way of
				// getting if a font is monospaced or not.
				FormattedText formatted = new FormattedText("i.", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
				                                            tf, 12f, Brushes.Black, pixelsPerDip);
				FormattedText formatted2 = new FormattedText("mw", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
				                                             tf, 12f, Brushes.Black, pixelsPerDip);
				return formatted.Width == formatted2.Width;
			}

			public FontFamily FontFamily { get; private set; }
			public string FontName {
				get { return FontFamily.Source; }
			}
			
			bool isMonospaced;
			bool detecting;
			
			/// <summary>False until the font has been measured, which the first read starts.</summary>
			public bool IsMonospaced {
				get {
					if (!detecting) {
						detecting = true;
						DetectMonospaced();
					}
					return isMonospaced;
				}
				private set {
					if (isMonospaced != value) {
						isMonospaced = value;
						OnPropertyChanged();
					}
				}
			}
			
			public event PropertyChangedEventHandler PropertyChanged;
			
			protected virtual void OnPropertyChanged([CallerMemberName] string property = null)
			{
				if (PropertyChanged != null) {
					PropertyChanged(this, new PropertyChangedEventArgs(property));
				}
			}
		}
	}
	
	#region Converters
	[ValueConversion(typeof(int), typeof(double))]
	public class SDFontSizeConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			if (value == null)
				throw new ArgumentNullException("value");
			if (value is int)
				return ToPoints((int)value);
			throw new NotSupportedException("Cannot convert value of type " + value.GetType());
		}
		
		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
		{
			if (value == null)
				throw new ArgumentNullException("value");
			if (value is double)
				return FromPoints((double)value);
			throw new NotSupportedException("Cannot convert value of type " + value.GetType());
		}
		
		public static int FromPoints(double value)
		{
			return (int)Math.Round(value * 72.0 / 96.0);
		}

		public static double ToPoints(int value)
		{
			return Math.Round(value * 96.0 / 72.0);
		}
	}
	
	[ValueConversion(typeof(bool), typeof(FontWeight))]
	class BoolToFontWeightConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
		{
			if (value is bool) {
				return (bool)value ? FontWeights.Bold : FontWeights.Normal;
			}
			throw new NotSupportedException();
		}
		
		public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
		{
			throw new NotSupportedException();
		}
	}
	#endregion
}
