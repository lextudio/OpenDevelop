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
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

using Debugger.AddIn.TreeModel;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;

namespace Debugger.AddIn.Tooltips
{
	public partial class DebuggerTooltipControl : Popup, ITooltip
	{
		static Point ChildPopupOffset = new Point(16, 15);
		
		public DebuggerTooltipControl ChildTooltip { get; private set; }
		/// <summary>The tip of which this one shows the members of a row; null for the first one.</summary>
		DebuggerTooltipControl parentTooltip;
		readonly IEnumerator<TreeNode> treeNodesGenerator;
		readonly ObservableCollection<TreeNode> treeNodes;
		
		public DebuggerTooltipControl(IEnumerable<TreeNode> treeNodesGenerator)
		{
			InitializeComponent();
			
			this.treeNodesGenerator = treeNodesGenerator.GetEnumerator();
			treeNodes = new ObservableCollection<TreeNode>();
			GetNextItems();
			this.dataGrid.ItemsSource = treeNodes;
			
			// Only the leaf of the tooltip has this set to false
			// Therefore it will automatically close if something else gets focus
			this.StaysOpen = false;
			this.Placement = PlacementMode.Absolute;
		}
		
		public DebuggerTooltipControl(params TreeNode[] treeNodes)
			: this((IEnumerable<TreeNode>)treeNodes)
		{
		}
		
		private async void Expand_Click(object sender, RoutedEventArgs e)
		{
			var clickedButton = (ToggleButton)e.OriginalSource;
			var clickedNode = (TreeNode)clickedButton.DataContext;
			
			if (clickedButton.IsChecked == true && clickedNode.GetChildren != null) {
				IEnumerable<TreeNode> children;
				try {
					children = await clickedNode.GetChildren().ConfigureAwait(true);
				} catch (Exception ex) {
					AddInLog.Log.Warn("The members of " + clickedNode.Name + " could not be read: " + ex.Message);
					clickedButton.IsChecked = false;
					return;
				}
				// Closed, collapsed again, or another row expanded while they were read.
				if (!this.IsOpen || clickedButton.IsChecked != true || this.ChildTooltip is { IsOpen: true })
					return;
				// None: the program has gone on meanwhile.
				if (!children.Any()) {
					clickedButton.IsChecked = false;
					return;
				}
				Point popupPos = clickedButton.PointToScreenInDeviceIndependentUnits(ChildPopupOffset);
				this.ChildTooltip = new DebuggerTooltipControl(children) {
					// We can not use placement target otherwise we would get too deep logical tree
					Placement = PlacementMode.Absolute,
					HorizontalOffset = popupPos.X,
					VerticalOffset = popupPos.Y,
					parentTooltip = this,
				};
				
				// The child is now tracking the focus
				this.StaysOpen = true;
				this.ChildTooltip.StaysOpen = false;
				
				this.ChildTooltip.Closed += delegate {
					// The null will have the effect of ignoring the next click
					clickedButton.IsChecked = clickedButton.IsMouseOver ? (bool?)null : false;
					// Either keep closing or make us the new leaf
					if (this.IsMouseOver) {
						this.StaysOpen = false;
					} else {
						this.IsOpen = false;
					}
				};
				this.ChildTooltip.IsOpen = true;
			}
		}
		
		(string FileName, int Line, string Expression)? pinTarget;

		/// <summary>Where the expression this tip shows sits in source; set, the tip offers to pin it there.</summary>
		public (string FileName, int Line, string Expression)? PinTarget {
			get => pinTarget;
			set {
				pinTarget = value;
				PinButton.Visibility = value != null ? Visibility.Visible : Visibility.Collapsed;
			}
		}

		void PinButton_Click(object sender, RoutedEventArgs e)
		{
			if (pinTarget is not { } target)
				return;
			PinnedDataTips.Add(target.FileName, target.Line, target.Expression);
			PinnedDataTipView.Update();
			IsOpen = false;
		}

		/// <summary>Presses the pin button, as a click on it does (for tests: the tip is a popup outside the UI tree).</summary>
		internal void PressPin() => PinButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

		bool ITooltip.CloseWhenMouseMovesAway {
			get {
				// The list of visualizers is beside the tip, and the editor hears the mouse in it too.
				return this.ChildTooltip == null && VisualizerPicker.Open is not { IsLoaded: true, IsDropDownOpen: true };
			}
		}

		protected override void OnClosed(EventArgs e)
		{
			// Closing the popup does not normally cause LostFocus on the textbox so we have to update it manually
			TextBox textBox = FocusManager.GetFocusedElement(this) as TextBox;
			if (textBox != null) {
				BindingExpression be = textBox.GetBindingExpression(TextBox.TextProperty);
				be.UpdateSource();
			}

			base.OnClosed(e);

			if (this.ChildTooltip != null) {
				this.ChildTooltip.IsOpen = false;
			}
		}
		
		/// <summary>
		/// A tip in which a value was changed has the keyboard, and it is a window of its own: Escape and the keys of the debugger would
		/// end here. Escape takes back what is being typed, else it closes the tips; a function key closes them and goes to the editor.
		/// </summary>
		protected override void OnPreviewKeyDown(KeyEventArgs e)
		{
			base.OnPreviewKeyDown(e);
			// The keys of an open menu or list of a row come here too.
			if (e.Handled || e.OriginalSource is MenuItem or System.Windows.Controls.ContextMenu or ComboBoxItem or ComboBox)
				return;
			// F10 is a system key on Windows.
			var key = e.Key == Key.System ? e.SystemKey : e.Key;
			var box = Keyboard.FocusedElement as TextBox;
			if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) {
				e.Handled = true;
				if (VisualizerPicker.Open is { } picker)
					picker.IsDropDownOpen = false;
				else if (box?.DataContext is TreeNode node && box.Text != node.EditableValue)
					box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
				else
					CloseAndFocusEditor();
			} else if (IsForTheEditor(key, Keyboard.Modifiers)) {
				e.Handled = true;
				// The value counts for the step.
				box?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
				if (CloseAndFocusEditor() is { } editor && PresentationSource.FromVisual(editor) is { } source)
					InputManager.Current.ProcessInput(new KeyEventArgs(e.KeyboardDevice, source, e.Timestamp, key) {
						RoutedEvent = Keyboard.PreviewKeyDownEvent
					});
			}
		}

		/// <summary>The function keys, but not Shift+F10 (the menu of the value) and Alt+F4.</summary>
		public static bool IsForTheEditor(Key key, ModifierKeys modifiers)
			=> key is >= Key.F1 and <= Key.F24 && (key, modifiers) is not ((Key.F10, ModifierKeys.Shift) or (Key.F4, ModifierKeys.Alt));

		UIElement CloseAndFocusEditor()
		{
			var first = this;
			while (first.parentTooltip != null)
				first = first.parentTooltip;
			var editor = first.PlacementTarget;
			editor?.Focus();
			first.IsOpen = false; // and with it those of the members
			return editor;
		}

		void CopyMenuItemClick(object sender, RoutedEventArgs e)
		{
			ValueNode node = ((MenuItem)sender).DataContext as ValueNode;
			if (node != null) {
				SD.Clipboard.SetText(node.FullText);
			}
		}
		
		void DataGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
		{
			if (e.ExtentHeight > e.ViewportHeight) {
				if (Math.Abs(e.ExtentHeight - e.VerticalOffset - e.ViewportHeight) < 2)
					GetNextItems();
			}
		}

		void GetNextItems(int max = 25)
		{
			int count = 0;
			while (treeNodesGenerator.MoveNext()) {
				treeNodes.Add(treeNodesGenerator.Current);
				count++;
				if (count >= max)
					return;
			}
		}
	}
}