#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor.Commands;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// The box over a name in the editor, in which the user types the new one, with the choices of the rename below it.
	///
	/// It is an adorner of the text view and no popup or window, so nothing can put it at another place than the name. The adorner
	/// layer is beside the TextArea and not in it: the editor's own key and text handlers do not see what is typed here, and the
	/// input method works as in every other text box.
	/// </summary>
	internal sealed class RenameBox : Adorner
	{
		readonly TextArea textArea;
		readonly TextView textView;
		readonly TextDocument document;
		readonly RenameInput input;
		readonly int nameStart, nameLength;
		readonly Canvas root = new() { ClipToBounds = true }; // without a background: a click beside the box is one in the editor
		AdornerLayer? layer;
		// From the corner of the box to its first character: the border and the margin of a text box.
		Point textInset = new(3, 1);

		internal readonly TextBox NameBox = new() { Padding = new Thickness(0), BorderThickness = new Thickness(1), MinHeight = 0, Template = CreateTemplate() };
		internal readonly Border ErrorArea = new() { Padding = new Thickness(4, 1, 4, 1), BorderThickness = new Thickness(1) };
		internal readonly Border OptionsArea = new() { Padding = new Thickness(6, 2, 6, 2), BorderThickness = new Thickness(1), Cursor = Cursors.Arrow };
		internal readonly CheckBox OverloadsCheckBox;

		internal RenameBox(TextArea textArea, RenameInput input, int nameStart, int nameLength) : base(textArea.TextView)
		{
			this.textArea = textArea;
			this.input = input;
			this.nameStart = nameStart;
			this.nameLength = nameLength;
			textView = textArea.TextView;
			document = textArea.Document;

			foreach (var property in new[] { TextElement.FontFamilyProperty, TextElement.FontSizeProperty, TextElement.FontWeightProperty, TextElement.FontStyleProperty, TextElement.FontStretchProperty })
				NameBox.SetBinding(property, new Binding { Source = textView, Path = new PropertyPath(property) });
			NameBox.SetBinding(TextBox.TextProperty, new Binding(nameof(RenameInput.NewName)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
			NameBox.SetBinding(System.Windows.Controls.Primitives.TextBoxBase.IsReadOnlyProperty, new Binding(nameof(RenameInput.IsChecking)) { Mode = BindingMode.OneWay });
			NameBox.SetResourceReference(Control.BackgroundProperty, "WindowBackground");
			NameBox.SetResourceReference(Control.ForegroundProperty, "Foreground");
			NameBox.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Foreground");
			AutomationProperties.SetName(NameBox, Text("RenameMemberText"));

			var error = new TextBlock();
			error.SetBinding(TextBlock.TextProperty, new Binding(nameof(RenameInput.Error)));
			error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorForeground");
			ErrorArea.Child = error;
			ErrorArea.SetResourceReference(Border.BorderBrushProperty, "ErrorForeground");

			OverloadsCheckBox = Choice("RenameOverloads", nameof(RenameInput.RenameOverloads));
			OverloadsCheckBox.Visibility = input.HasOverloadChoice ? Visibility.Visible : Visibility.Collapsed;
			OptionsArea.Child = new StackPanel {
				Children = { OverloadsCheckBox, Choice("RenameIncludeComments", nameof(RenameInput.RenameInComments)), Choice("RenameIncludeStrings", nameof(RenameInput.RenameInStrings)) }
			};
			OptionsArea.SetResourceReference(Border.BorderBrushProperty, "Border");

			foreach (var area in new[] { ErrorArea, OptionsArea }) {
				area.SetResourceReference(Border.BackgroundProperty, "PopupBackground");
				// Not the font of the editor.
				area.SetResourceReference(TextElement.FontFamilyProperty, SystemFonts.MessageFontFamilyKey);
				area.SetResourceReference(TextElement.FontSizeProperty, SystemFonts.MessageFontSizeKey);
				area.MouseDown += (_, e) => e.Handled = true;
			}

			root.DataContext = input;
			root.Children.Add(OptionsArea);
			root.Children.Add(ErrorArea);
			root.Children.Add(NameBox);
			KeyboardNavigation.SetTabNavigation(root, KeyboardNavigationMode.Cycle);
			root.KeyDown += OnRootKeyDown;
			root.LostKeyboardFocus += OnRootLostKeyboardFocus;
			AddVisualChild(root);
			ShowError();
		}

		static string Text(string name) => StringParser.Parse("${res:SharpDevelop.Refactoring." + name + "}");

		static CheckBox Choice(string text, string property)
		{
			var box = new CheckBox { Content = Text(text), Margin = new Thickness(0, 2, 0, 2) };
			box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(property) { Mode = BindingMode.TwoWay });
			box.SetResourceReference(Control.ForegroundProperty, "Foreground");
			return box;
		}

		/// <summary>Only a border and the text: the boxes of the themes have a padding, which would move the text off the name.</summary>
		static ControlTemplate CreateTemplate()
		{
			var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
			host.SetValue(FocusableProperty, false);
			var border = new FrameworkElementFactory(typeof(Border));
			foreach (var property in new[] { Border.BackgroundProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty })
				border.SetValue(property, new TemplateBindingExtension(property));
			border.AppendChild(host);
			return new ControlTemplate(typeof(TextBox)) { VisualTree = border };
		}

		/// <summary>The box that is open in the editor, or null.</summary>
		internal static RenameBox? Of(TextArea textArea) => textArea.TextView.Services.GetService(typeof(RenameBox)) as RenameBox;

		/// <summary>Opens the box over the name and gives it the keyboard. It closes itself when the input has ended.</summary>
		/// <returns>False when the editor is not shown.</returns>
		internal bool Open()
		{
			layer = AdornerLayer.GetAdornerLayer(textView);
			if (layer == null)
				return false;
			textView.Services.AddService(typeof(RenameBox), this);
			input.Finished += OnFinished;
			input.PropertyChanged += OnInputChanged;
			document.Changed += OnDocumentChanged;
			textView.DocumentChanged += OnEditorGone;
			textView.Unloaded += OnEditorGone;
			textView.VisualLinesChanged += OnPlaceChanged;
			textView.ScrollOffsetChanged += OnPlaceChanged;
			textView.SizeChanged += OnPlaceChanged;
			textView.MouseHover += OnTextHover;
			NameBox.SizeChanged += OnNameBoxSizeChanged;
			ErrorArea.SizeChanged += OnPlaceChanged;
			OptionsArea.SizeChanged += OnPlaceChanged;
			layer.Add(this);
			ScrollToName();
			Place();
			// After the menu that started this gave the focus back.
			Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusName);
			return true;
		}

		internal void FocusName()
		{
			if (layer == null)
				return;
			NameBox.Focus();
			NameBox.SelectAll();
		}

		void OnFinished(object? sender, EventArgs e)
		{
			bool hadFocus = root.IsKeyboardFocusWithin;
			var oldLayer = layer;
			layer = null; // the focus leaves the box below
			textView.Services.RemoveService(typeof(RenameBox));
			input.Finished -= OnFinished;
			input.PropertyChanged -= OnInputChanged;
			document.Changed -= OnDocumentChanged;
			textView.DocumentChanged -= OnEditorGone;
			textView.Unloaded -= OnEditorGone;
			textView.VisualLinesChanged -= OnPlaceChanged;
			textView.ScrollOffsetChanged -= OnPlaceChanged;
			textView.SizeChanged -= OnPlaceChanged;
			textView.MouseHover -= OnTextHover;
			if (hadFocus)
				textArea.Focus();
			oldLayer?.Remove(this);
		}

		void OnInputChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(RenameInput.Error))
				ShowError();
			else if (e.PropertyName == nameof(RenameInput.NewName))
				ScrollToName();
		}

		void ShowError()
		{
			ErrorArea.Visibility = input.Error == null ? Visibility.Collapsed : Visibility.Visible;
			NameBox.SetResourceReference(Control.BorderBrushProperty, input.Error == null ? "Selection" : "ErrorForeground");
		}

		// The name may be at another place now, or gone.
		void OnDocumentChanged(object? sender, DocumentChangeEventArgs e) => input.Cancel();
		void OnEditorGone(object? sender, EventArgs e) => input.Cancel();

		// No tooltip of the code: it would be a window over the box.
		static void OnTextHover(object sender, MouseEventArgs e) => e.Handled = true;

		void OnRootKeyDown(object sender, KeyEventArgs e)
		{
			if (Keyboard.Modifiers != ModifierKeys.None)
				return;
			// The Enter and Escape of an input method come as Key.ImeProcessed.
			switch (e.Key) {
				case Key.Enter:
					e.Handled = true;
					_ = input.AcceptAsync();
					break;
				case Key.Escape:
					e.Handled = true;
					input.Cancel();
					break;
				case Key.Up or Key.Down or Key.PageUp or Key.PageDown:
					e.Handled = true; // the editor around it would scroll
					break;
			}
		}

		void OnRootLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
			// Not when the whole IDE loses it (the user may copy a name elsewhere), nor for the box's own menu.
			if (layer == null || e.NewFocus is null or System.Windows.Controls.ContextMenu or MenuItem || e.NewFocus is Visual visual && root.IsAncestorOf(visual))
				return;
			input.Cancel();
		}

		void OnPlaceChanged(object? sender, EventArgs e) => Place();

		void OnNameBoxSizeChanged(object sender, SizeChangedEventArgs e)
		{
			if (NameBox.HorizontalOffset == 0 && NameBox.Text.Length > 0) {
				Rect first = NameBox.GetRectFromCharacterIndex(0);
				if (!first.IsEmpty && first.X is >= 0 and < 20 && first.Y is >= 0 and < 20)
					textInset = first.TopLeft;
			}
			Place();
		}

		void ScrollToName()
		{
			var start = new TextViewPosition(document.GetLocation(nameStart));
			var end = new TextViewPosition(document.GetLocation(nameStart + nameLength));
			textView.MakeVisible(new Rect(textView.GetVisualPosition(start, VisualYPosition.LineTop), textView.GetVisualPosition(end, VisualYPosition.LineBottom)));
		}

		/// <summary>Puts the box over the name, the error beside it and the choices below, or above where there is no room.</summary>
		void Place()
		{
			if (layer == null || !textView.VisualLinesValid)
				return;
			VisualLine? line = textView.GetVisualLine(document.GetLineByOffset(nameStart).LineNumber);
			if (line == null) {
				Canvas.SetTop(NameBox, -10000); // scrolled away; hidden, it would lose the keyboard
				Canvas.SetTop(ErrorArea, -10000);
				Canvas.SetTop(OptionsArea, -10000);
				return;
			}
			Point At(int offset) => line.GetVisualPosition(line.GetVisualColumn(offset - line.FirstDocumentLine.Offset), VisualYPosition.TextTop) - textView.ScrollOffset;
			Point name = At(nameStart), end = At(nameStart + nameLength);
			double width = textView.ActualWidth, height = textView.ActualHeight;
			double left = name.X - textInset.X, top = name.Y - textInset.Y;
			double room = Math.Max(40, width - Math.Max(0, left));
			NameBox.MaxWidth = room;
			NameBox.MinWidth = Math.Min(room, Math.Max(20, end.X - name.X + 2 * textInset.X));
			Canvas.SetLeft(NameBox, left);
			Canvas.SetTop(NameBox, top);

			double bottom = top + Math.Max(NameBox.ActualHeight, textView.DefaultLineHeight) + 2;
			Size error = ErrorArea.IsVisible ? ErrorArea.RenderSize : default, options = OptionsArea.RenderSize;
			double errorLeft = left + NameBox.ActualWidth + 4;
			bool errorBeside = errorLeft + error.Width <= width;
			double below = options.Height + (errorBeside ? 0 : error.Height + 2);
			// From here down, or up to here.
			double y = bottom + below <= height || top - 2 - below < 0 ? bottom : top - 2 - below;
			Canvas.SetLeft(ErrorArea, errorBeside ? errorLeft : Math.Max(0, Math.Min(left, width - error.Width)));
			Canvas.SetTop(ErrorArea, errorBeside ? top : y);
			Canvas.SetLeft(OptionsArea, Math.Max(0, Math.Min(left, width - options.Width)));
			Canvas.SetTop(OptionsArea, errorBeside ? y : y + error.Height + 2);
		}

		protected override int VisualChildrenCount => 1;

		protected override Visual GetVisualChild(int index) => index == 0 ? root : throw new ArgumentOutOfRangeException(nameof(index));

		protected override Size MeasureOverride(Size constraint)
		{
			root.Measure(textView.RenderSize);
			return textView.RenderSize;
		}

		protected override Size ArrangeOverride(Size finalSize)
		{
			root.Arrange(new Rect(finalSize));
			return finalSize;
		}
	}
}
