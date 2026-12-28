using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The row of a list's <c>FormatString</c>: its text, and a dialog with the usual formats.</summary>
	public sealed class FormatStringEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
			=> FormsRowEditor.Create(new TextBoxEditor().ResolveEditor(propertyItem), async owner => {
				var before = propertyItem.Value as string ?? "";
				var dialog = new FormatStringDialog(before);
				if (propertyItem.Instance is IFormsComponentRow row && FormsRowEditor.Show(dialog, owner) && dialog.Format != before)
					await row.View.SetFormatStringAsync(row.Name, dialog.Format);
			});
	}

	/// <summary>The row of a <c>MaskedTextBox.Mask</c>: its text, and a dialog with the usual masks.</summary>
	public sealed class MaskEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
			=> FormsRowEditor.Create(new TextBoxEditor().ResolveEditor(propertyItem), owner => EditAsync(propertyItem.Instance, propertyItem.Value as string ?? "", owner));

		internal static async System.Threading.Tasks.Task EditAsync(object instance, string before, Window owner)
		{
			var dialog = new MaskDialog(before);
			if (instance is IFormsComponentRow row && FormsRowEditor.Show(dialog, owner) && dialog.Mask != before)
				await row.View.SetMaskAsync(row.Name, dialog.Mask);
		}
	}

	/// <summary>A list on the left, what belongs to the chosen entry on the right, and OK only for a valid text.</summary>
	abstract class ValueTextDialog : Window
	{
		protected readonly ListBox list = new() { MinWidth = 170 };
		protected readonly StackPanel details = new() { Margin = new Thickness(12, 0, 0, 0) };

		readonly Button ok;

		protected ValueTextDialog(string title)
		{
			Title = title;
			Width = 480;
			Height = 320;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ShowInTaskbar = false;
			ResizeMode = ResizeMode.CanResizeWithGrip;
			SetResourceReference(BackgroundProperty, "ToolWindowBackground");
			AutomationProperties.SetAutomationId(list, "kind");
			DockPanel.SetDock(list, Dock.Left);
			Content = FormsRowEditor.Body(new DockPanel { Children = { list, details } }, FormsRowEditor.Footer(this, out ok));
			Loaded += (_, _) => ((list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as UIElement) ?? list).Focus();
		}

		protected FrameworkElement Labelled(string label, FrameworkElement control, string id)
		{
			AutomationProperties.SetName(control, label);
			AutomationProperties.SetAutomationId(control, id);
			var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 2) }, control } };
			details.Children.Add(panel);
			return panel;
		}

		/// <summary>The sample, or that the text is not valid, which nobody can accept.</summary>
		protected void ShowResult(TextBlock result, string text)
		{
			result.Text = text ?? DesignerText.Get("Designer.Format.Invalid", "Not valid");
			ok.IsEnabled = text != null;
		}
	}

	sealed class FormatStringDialog : ValueTextDialog
	{
		readonly ComboBox decimals = new() { ItemsSource = Enumerable.Range(0, 100).ToList() };
		readonly ComboBox dates = new();
		readonly TextBox custom = new();
		readonly TextBlock sample = new() { TextWrapping = TextWrapping.Wrap };

		public string Format => ValueFormats.Write((FormatKind)Math.Max(list.SelectedIndex, 0), decimals.SelectedIndex, ValueFormats.Dates[Math.Max(dates.SelectedIndex, 0)], custom.Text);

		public FormatStringDialog(string format) : base(DesignerText.Get("Designer.Format.Title", "Format String"))
		{
			// In the order of FormatKind.
			foreach (var name in new[] {
				DesignerText.Get("Designer.Format.None", "No formatting"), DesignerText.Get("Designer.Format.Number", "Number"), DesignerText.Get("Designer.Format.Currency", "Currency"),
				DesignerText.Get("Designer.Format.DateTime", "Date and time"), DesignerText.Get("Designer.Format.Scientific", "Scientific"), DesignerText.Get("Designer.Format.Custom", "Custom")
			}) list.Items.Add(name);
			foreach (var date in ValueFormats.Dates) dates.Items.Add(ValueFormats.Sample(date, CultureInfo.CurrentCulture));
			var decimalsPart = Labelled(DesignerText.Get("Designer.Format.Decimals", "Decimal places:"), decimals, "decimals");
			var datesPart = Labelled(DesignerText.Get("Designer.Format.Type", "Type:"), dates, "date");
			var customPart = Labelled(DesignerText.Get("Designer.Format.CustomText", "Custom format:"), custom, "custom");
			Labelled(DesignerText.Get("Designer.Format.Sample", "Sample:"), sample, "");

			var (kind, places) = ValueFormats.Read(format);
			list.SelectedIndex = (int)kind;
			decimals.SelectedIndex = places;
			dates.SelectedIndex = Math.Max(ValueFormats.Dates.ToList().IndexOf(format), 0);
			custom.Text = format;
			list.SelectionChanged += (_, _) => Refresh();
			decimals.SelectionChanged += (_, _) => Refresh();
			dates.SelectionChanged += (_, _) => Refresh();
			custom.TextChanged += (_, _) => Refresh();
			Refresh();

			void Refresh()
			{
				var shown = (FormatKind)list.SelectedIndex;
				decimalsPart.Visibility = shown is FormatKind.Number or FormatKind.Currency or FormatKind.Scientific ? Visibility.Visible : Visibility.Collapsed;
				datesPart.Visibility = shown == FormatKind.DateTime ? Visibility.Visible : Visibility.Collapsed;
				customPart.Visibility = shown == FormatKind.Custom ? Visibility.Visible : Visibility.Collapsed;
				ShowResult(sample, ValueFormats.Sample(Format, CultureInfo.CurrentCulture));
			}
		}
	}

	sealed class MaskDialog : ValueTextDialog
	{
		readonly TextBox mask = new();
		readonly TextBox typed = new();
		readonly TextBlock shown = new() { TextWrapping = TextWrapping.Wrap };

		public string Mask => mask.Text;

		public MaskDialog(string current) : base(DesignerText.Get("Designer.Mask.Title", "Input Mask"))
		{
			var masks = new List<(string Name, string Mask)> {
				(DesignerText.Get("Designer.Properties.None", "(none)"), ""),
				(DesignerText.Get("Designer.Mask.Digits", "Number (5 digits)"), "00000"),
				(DesignerText.Get("Designer.Mask.Phone", "Phone number"), "(999) 000-0000"),
				(DesignerText.Get("Designer.Mask.Date", "Date"), "00/00/0000"),
				(DesignerText.Get("Designer.Format.DateTime", "Date and time"), "00/00/0000 90:00"),
				(DesignerText.Get("Designer.Mask.Time", "Time"), "90:00"),
				(DesignerText.Get("Designer.Mask.PostalCode", "Postal code"), "00000-9999"),
				(DesignerText.Get("Designer.Format.Custom", "Custom"), null)
			};
			foreach (var item in masks) list.Items.Add(string.IsNullOrEmpty(item.Mask) ? item.Name : item.Name + "   " + item.Mask);
			Labelled(DesignerText.Get("Designer.Mask.Mask", "Mask:"), mask, "mask");
			Labelled(DesignerText.Get("Designer.Mask.Try", "Try it:"), typed, "try");
			Labelled(DesignerText.Get("Designer.Mask.Shown", "The box shows:"), shown, "");
			mask.Text = current;
			Refresh();
			mask.TextChanged += (_, _) => Refresh();
			typed.TextChanged += (_, _) => Refresh();
			list.SelectionChanged += (_, _) => {
				if (list.SelectedIndex >= 0 && masks[list.SelectedIndex].Mask is { } chosen) mask.Text = chosen;
			};

			void Refresh()
			{
				var index = masks.FindIndex(item => item.Mask == mask.Text);
				list.SelectedIndex = index < 0 ? masks.Count - 1 : index;
				ShowResult(shown, ValueFormats.Masked(mask.Text, typed.Text, CultureInfo.CurrentCulture));
			}
		}
	}
}
