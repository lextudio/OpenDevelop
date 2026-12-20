using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The extension classifications the editor has drawn whose style is user-visible (VS's ClassificationStyle.IsUserVisible),
	/// and the user's color overrides for them, which the Fonts and Colors page edits. Overrides apply to both themes.
	/// </summary>
	public static class ExtensionClassificationColors
	{
		static readonly object gate = new object();
		static readonly Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.Ordinal);

		/// <summary>Reads a stored value; the IDE's properties by default (tests replace it).</summary>
		public static Func<string, string> Read { get; set; } = key => SD.GetService<IPropertyService>()?.Get(key, (string)null);

		/// <summary>Stores a value, null removing it; the IDE's properties by default (tests replace it).</summary>
		public static Action<string, string> Write { get; set; } = (key, value) => {
			IPropertyService properties = SD.GetService<IPropertyService>();
			if (properties == null)
				return;
			if (value == null)
				properties.Remove(key);
			else
				properties.Set(key, value);
		};

		/// <summary>Raised after the overrides change, so open editors can redraw.</summary>
		public static event EventHandler Changed;

		/// <summary>Notes a user-visible classification the editor drew, by its type name and the style's display name.</summary>
		public static void Register(string name, string displayName)
		{
			if (string.IsNullOrWhiteSpace(name))
				return;
			lock (gate)
				known[name] = string.IsNullOrWhiteSpace(displayName) ? name : displayName;
		}

		/// <summary>The registered classifications, by display name: (type name, display name).</summary>
		public static IReadOnlyList<(string Name, string DisplayName)> Known {
			get {
				lock (gate)
					return known.Select(p => (p.Key, p.Value)).OrderBy(p => p.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
			}
		}

		static string Key(string name, bool background) => "ExtensionClassification." + name + (background ? ".Background" : ".Foreground");

		/// <summary>The user's color for a classification's foreground or background; null to keep the extension's.</summary>
		public static Color? Override(string name, bool background)
			=> string.IsNullOrWhiteSpace(name) ? null : Parse(Read(Key(name, background)));

		/// <summary>Stores (or, with null, clears) the user's colors for a classification.</summary>
		public static void SetOverride(string name, Color? foreground, Color? background)
		{
			Write(Key(name, false), foreground is { } f ? Format(f) : null);
			Write(Key(name, true), background is { } b ? Format(b) : null);
		}

		internal static void RaiseChanged() => Changed?.Invoke(null, EventArgs.Empty);

		/// <summary>A color as "#RRGGBB" (or "#AARRGGBB" when not opaque).</summary>
		public static string Format(Color color)
			=> color.A == 255 ? string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B)
				: string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", color.A, color.R, color.G, color.B);

		/// <summary>A "#RRGGBB", "#AARRGGBB" or named color; null for blank or unreadable text.</summary>
		public static Color? Parse(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				return null;
			try {
				return ColorConverter.ConvertFromString(text.Trim()) is Color color ? color : null;
			} catch (FormatException) {
				return null;
			}
		}
	}

	/// <summary>
	/// Tools > Options > Text Editor > Fonts and Colors: the user-visible extension classifications the editor has drawn,
	/// each with a foreground and background color that replace the extension's when set.
	/// </summary>
	public sealed class ExtensionClassificationColorsPanel : IOptionPanel
	{
		readonly Grid grid = new Grid();
		readonly Dictionary<string, (TextBox Foreground, TextBox Background)> editors = new Dictionary<string, (TextBox, TextBox)>(StringComparer.Ordinal);
		readonly Action<string> warn;

		public ExtensionClassificationColorsPanel() : this(message => SD.MessageService.ShowWarning(message)) { }

		public ExtensionClassificationColorsPanel(Action<string> warn)
		{
			this.warn = warn ?? throw new ArgumentNullException(nameof(warn));
		}

		public object Owner { get; set; }

		public object Control => control ??= new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8) };
		ScrollViewer control;

		/// <summary>The foreground and background boxes of a classification, by its type name.</summary>
		public (TextBox Foreground, TextBox Background) Editors(string name) => editors[name];

		public void LoadOptions()
		{
			grid.Children.Clear();
			grid.RowDefinitions.Clear();
			grid.ColumnDefinitions.Clear();
			editors.Clear();
			for (int c = 0; c < 3; c++)
				grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
			var known = ExtensionClassificationColors.Known;
			if (known.Count == 0) {
				Add(new TextBlock { Text = Res("NoItems", "No extension classifications have been shown yet. Open a file an extension classifies to list them."), TextWrapping = TextWrapping.Wrap }, 0, 3);
				return;
			}
			Add(new TextBlock { Text = Res("Item", "Item"), FontWeight = FontWeights.SemiBold }, 0);
			Add(new TextBlock { Text = Res("Foreground", "Foreground (e.g. #RRGGBB; empty keeps the extension's)"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0) }, 1, newRow: false);
			Add(new TextBlock { Text = Res("Background", "Background"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0) }, 2, newRow: false);
			foreach (var (name, displayName) in known) {
				var foreground = new TextBox { Text = Text(ExtensionClassificationColors.Override(name, false)), Margin = new Thickness(8, 2, 0, 2) };
				var background = new TextBox { Text = Text(ExtensionClassificationColors.Override(name, true)), Margin = new Thickness(8, 2, 0, 2) };
				Add(new TextBlock { Text = StringParser.Parse(displayName), VerticalAlignment = VerticalAlignment.Center, ToolTip = name }, 0);
				Add(foreground, 1, newRow: false);
				Add(background, 2, newRow: false);
				editors[name] = (foreground, background);
			}
		}

		/// <summary>The page's text in the UI language; the English one where no resources are loaded (unit tests).</summary>
		static string Res(string name, string english)
		{
			try {
				return ResourceService.GetString("Dialog.Options.IDEOptions.TextEditor.FontsAndColors." + name) ?? english;
			} catch (Exception) {
				return english;
			}
		}

		static string Text(Color? color) => color is { } c ? ExtensionClassificationColors.Format(c) : string.Empty;

		void Add(FrameworkElement element, int column, int span = 1, bool newRow = true)
		{
			if (newRow)
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			Grid.SetRow(element, grid.RowDefinitions.Count - 1);
			Grid.SetColumn(element, column);
			Grid.SetColumnSpan(element, span);
			grid.Children.Add(element);
		}

		public bool SaveOptions()
		{
			var colors = new List<(string Name, Color? Foreground, Color? Background)>();
			foreach (var pair in editors) {
				if (!TryRead(pair.Value.Foreground, out Color? foreground) || !TryRead(pair.Value.Background, out Color? background)) {
					warn(string.Format(Res("InvalidColor", "{0}: a color must be #RRGGBB, #AARRGGBB or a color name."), pair.Key));
					return false;
				}
				colors.Add((pair.Key, foreground, background));
			}
			foreach (var (name, foreground, background) in colors)
				ExtensionClassificationColors.SetOverride(name, foreground, background);
			if (colors.Count > 0)
				ExtensionClassificationColors.RaiseChanged();
			return true;
		}

		static bool TryRead(TextBox box, out Color? color)
		{
			color = string.IsNullOrWhiteSpace(box.Text) ? null : ExtensionClassificationColors.Parse(box.Text);
			return color != null || string.IsNullOrWhiteSpace(box.Text);
		}
	}
}
