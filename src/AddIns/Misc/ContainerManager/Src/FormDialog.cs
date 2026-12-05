using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.ContainerManager
{
	/// <summary>A small labelled-fields dialog with an optional live preview line (used to show the exact command).</summary>
	public sealed class FormDialog : Window
	{
		readonly TextBox[] boxes;

		public FormDialog(string title, IReadOnlyList<(string Label, string Initial)> fields, Func<string[], string>? preview = null)
		{
			Title = title;
			Width = 520;
			SizeToContent = SizeToContent.Height;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			var grid = new Grid { Margin = new Thickness(12) };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition());
			boxes = new TextBox[fields.Count];
			for (int i = 0; i < fields.Count; i++) {
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				var label = new TextBlock { Text = fields[i].Label, Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
				var box = new TextBox { Text = fields[i].Initial, Margin = new Thickness(0, 2, 0, 2) };
				Grid.SetRow(label, i); Grid.SetRow(box, i); Grid.SetColumn(box, 1);
				grid.Children.Add(label); grid.Children.Add(box);
				boxes[i] = box;
			}
			int row = fields.Count;
			TextBlock? previewText = null;
			if (preview != null) {
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				previewText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4), FontFamily = new System.Windows.Media.FontFamily("Menlo") };
				Grid.SetRow(previewText, row); Grid.SetColumnSpan(previewText, 2);
				grid.Children.Add(previewText);
				row++;
				void Update()
				{
					try { previewText.Text = preview(Values); } catch (ContainerOperationException ex) { previewText.Text = ex.Message; }
				}
				foreach (var b in boxes) b.TextChanged += (_, _) => Update();
				Update();
			}
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
			var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
			ok.Click += (_, _) => DialogResult = true;
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
			buttons.Children.Add(ok); buttons.Children.Add(cancel);
			Grid.SetRow(buttons, row); Grid.SetColumnSpan(buttons, 2);
			grid.Children.Add(buttons);
			Content = grid;
		}

		public string[] Values => boxes.Select(b => b.Text.Trim()).ToArray();

		/// <summary>Splits a comma-separated field into trimmed, non-empty entries.</summary>
		public static string[] Split(string value) =>
			value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	}
}
