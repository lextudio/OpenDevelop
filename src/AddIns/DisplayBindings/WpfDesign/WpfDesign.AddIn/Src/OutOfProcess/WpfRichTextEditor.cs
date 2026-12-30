#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

using ICSharpCode.SharpDevelop.Designer.Remote;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using ICSharpCode.SharpDevelop.Designer.Presentation;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>Properties-pad entry point for the same portable direct-Run subset as canvas editing.</summary>
	public sealed class WpfRichTextEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			var panel = new DockPanel { LastChildFill = true };
			var button = new Button { Content = "…", ToolTip = DesignerText.Get("Designer.Edit.FormattedText", "Edit formatted text"), MinWidth = 22, Padding = new Thickness(3, 0, 3, 0) };
			button.Click += (_, _) => Edit(propertyItem, button);
			DockPanel.SetDock(button, Dock.Right); panel.Children.Add(button);
			panel.Children.Add(new TextBlock { Text = Convert.ToString(propertyItem.Value), Margin = new Thickness(5, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
			return panel;
		}

		static void Edit(PropertyItem item, FrameworkElement owner)
		{
			if (item.Instance is not WpfSurfaceElementPropertyAdapter adapter || item.PropertyDescriptor is not WpfSurfacePropertyDescriptor descriptor)
				return;
			var editor = CreateBox(descriptor.RichTextRuns);
			var dialog = new Window { Title = DesignerText.Get("Designer.Edit.FormattedText", "Edit formatted text"), Owner = Window.GetWindow(owner), Width = 560, Height = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner };
			var root = new DockPanel();
			var toolbar = new ToolBar { Margin = new Thickness(8, 8, 8, 0) };
			toolbar.Items.Add(Button("B", () => editor.Selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold)));
			toolbar.Items.Add(Button("I", () => editor.Selection.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Italic)));
			toolbar.Items.Add(Button("U", () => ToggleDecoration(editor, TextDecorationLocation.Underline)));
			toolbar.Items.Add(Button("S", () => ToggleDecoration(editor, TextDecorationLocation.Strikethrough)));
			DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
			var ok = new Button { Content = DesignerText.Button("Global.OKButtonText", "OK"), IsDefault = true, MinWidth = 76, Margin = new Thickness(4, 0, 0, 0) };
			var cancel = new Button { Content = DesignerText.Button("Global.CancelButtonText", "Cancel"), IsCancel = true, MinWidth = 76, Margin = new Thickness(4, 0, 0, 0) };
			ok.Click += async (_, _) => {
				if (!TryExtract(editor, out var runs)) {
					MessageBox.Show(dialog, DesignerText.Get("Designer.FormattedText.NotSaved", "Only direct text runs with supported formatting can be saved."), DesignerText.Get("Designer.FormattedText.Title", "Formatted text"), MessageBoxButton.OK, MessageBoxImage.Warning);
					return;
				}
				ok.IsEnabled = false;
				try {
					var result = await adapter.SetRichText(runs);
					if (!dialog.IsVisible)
						return;
					if (result.Accepted)
						dialog.DialogResult = true;
					else
						MessageBox.Show(dialog, result.Error, DesignerText.Get("Designer.FormattedText.Title", "Formatted text"), MessageBoxButton.OK, MessageBoxImage.Warning);
				} catch (Exception ex) {
					if (dialog.IsVisible)
						MessageBox.Show(dialog, ex.Message, DesignerText.Get("Designer.FormattedText.Title", "Formatted text"), MessageBoxButton.OK, MessageBoxImage.Warning);
				} finally {
					if (dialog.IsVisible) {
						ok.IsEnabled = true;
					}
				}
			};
			buttons.Children.Add(ok); buttons.Children.Add(cancel);
			DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons); root.Children.Add(editor); dialog.Content = root; dialog.ShowDialog();
		}

		static Button Button(string text, Action action) { var button = new Button { Content = text, MinWidth = 26 }; button.Click += (_, _) => action(); return button; }
		static void ToggleDecoration(RichTextBox editor, TextDecorationLocation location) { var values = editor.Selection.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection; var updated = new TextDecorationCollection(values ?? new TextDecorationCollection()); var existing = updated.FirstOrDefault(value => value.Location == location); if (existing != null) updated.Remove(existing); else updated.Add(location == TextDecorationLocation.Underline ? TextDecorations.Underline[0] : TextDecorations.Strikethrough[0]); editor.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, updated.Count == 0 ? null : updated); }
		internal static RichTextBox CreateBox(IEnumerable<DesignerRichTextRun> runs)
		{
			var paragraph = new Paragraph();
			foreach (var value in runs) paragraph.Inlines.Add(CreateRun(value));
			// With a document of its own: the one of a new box has an empty paragraph already, and TryExtract takes a single one.
			return new RichTextBox { Document = new FlowDocument(paragraph), Margin = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
		}

		static Run CreateRun(DesignerRichTextRun value) { var run = new Run(value.Text ?? ""); if (value.Bold) run.FontWeight = FontWeights.Bold; if (value.Italic) run.FontStyle = FontStyles.Italic; if (value.Underline || value.Strikethrough) { var decorations = new TextDecorationCollection(); if (value.Underline) decorations.Add(TextDecorations.Underline[0]); if (value.Strikethrough) decorations.Add(TextDecorations.Strikethrough[0]); run.TextDecorations = decorations; } if (!String.IsNullOrWhiteSpace(value.Foreground)) run.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value.Foreground)!); if (!String.IsNullOrWhiteSpace(value.FontFamily)) run.FontFamily = new FontFamily(value.FontFamily); if (Double.IsFinite(value.FontSize) && value.FontSize > 0) run.FontSize = value.FontSize; return run; }
		internal static bool TryExtract(RichTextBox editor, out IReadOnlyList<DesignerRichTextRun> result) {
			result = Array.Empty<DesignerRichTextRun>();
			RichTextRuns.CompleteTyping(editor);
			// Enter begins a paragraph. A TextBlock has none, so each becomes a line; empty ones at the end are left out.
			var blocks = editor.Document.Blocks.ToList();
			while (blocks.Count > 1 && blocks[^1] is Paragraph last && last.Inlines.All(inline => inline is Run { Text: null or "" })) blocks.RemoveAt(blocks.Count - 1);
			if (blocks.Count == 0 || blocks.Any(block => block is not Paragraph paragraph || paragraph.Inlines.Any(inline => inline is not Run and not LineBreak))) return false;
			var list = new List<DesignerRichTextRun>();
			// Null stands for the end of a paragraph.
			foreach (var inline in blocks.SelectMany((block, index) => index == 0 ? ((Paragraph)block).Inlines : ((Paragraph)block).Inlines.Prepend<Inline?>(null))) {
				if (inline is null or LineBreak) {
					list.Add(new DesignerRichTextRun { Text = Environment.NewLine });
					continue;
				}
				var run = (Run)inline;
				if (RichTextRuns.HasUnsupportedLocalValue(run) || HasLocal(run, TextElement.ForegroundProperty) && run.Foreground is not SolidColorBrush) return false;
				var decorations = run.TextDecorations;
				if (HasLocal(run, Inline.TextDecorationsProperty) && decorations?.Any(value => value.Location is not TextDecorationLocation.Underline and not TextDecorationLocation.Strikethrough || value.Pen != null) == true) return false;
				if (HasLocal(run, TextElement.FontWeightProperty) && run.FontWeight != FontWeights.Bold || HasLocal(run, TextElement.FontStyleProperty) && run.FontStyle != FontStyles.Italic) return false;
				list.Add(new DesignerRichTextRun { Text = run.Text ?? "", Bold = HasLocal(run, TextElement.FontWeightProperty) && run.FontWeight == FontWeights.Bold, Italic = HasLocal(run, TextElement.FontStyleProperty) && run.FontStyle == FontStyles.Italic, Underline = HasLocal(run, Inline.TextDecorationsProperty) && decorations?.Any(value => value.Location == TextDecorationLocation.Underline) == true, Strikethrough = HasLocal(run, Inline.TextDecorationsProperty) && decorations?.Any(value => value.Location == TextDecorationLocation.Strikethrough) == true, Foreground = HasLocal(run, TextElement.ForegroundProperty) ? ((SolidColorBrush)run.Foreground).Color.ToString() : "", FontFamily = HasLocal(run, TextElement.FontFamilyProperty) ? run.FontFamily.Source : "", FontSize = HasLocal(run, TextElement.FontSizeProperty) ? run.FontSize : Double.NaN });
			}
			result = RichTextRuns.WithoutEmpty(list);
			return true;
		}
		static bool HasLocal(DependencyObject value, DependencyProperty property) => value.ReadLocalValue(property) != DependencyProperty.UnsetValue;
	}
}
