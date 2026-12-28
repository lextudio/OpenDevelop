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
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using Debugger.AddIn.Pads.Controls;

namespace Debugger.AddIn.Breakpoints
{
	/// <summary>
	/// Interaction logic for BreakpointEditorPopup.xaml
	/// </summary>
	public partial class BreakpointEditorPopup : Popup, ITooltip
	{
		/// <summary>The editor that is open now, for the DevFlow "od.debug.breakpoint-popup" test action.</summary>
		internal static BreakpointEditorPopup Current { get; private set; }

		internal string StatementHeaderText => statementHeader.Visibility == Visibility.Visible ? statementHeader.Text : null;

		/// <summary>What choosing "Conditional" and typing the expression does.</summary>
		internal void SetConditionForTest(string expression)
		{
			conditionalAction.IsChecked = true;
			((BreakpointBookmark)DataContext).Condition = expression;
		}

		public BreakpointEditorPopup(BreakpointBookmark target)
		{
			InitializeComponent();
			Opened += delegate { Current = this; };
			Closed += delegate {
				if (Current == this)
					Current = null;
			};
			this.DataContext = target;
			condition.ContextFileName = target.FileName;
			condition.ContextTextLocation = target.Location;
			condition.FontFamily = new FontFamily(FontService.RenderingFamilyName(SD.EditorControlService.GlobalOptions.FontFamily));
			condition.FontSize = SD.EditorControlService.GlobalOptions.FontSize;
			if (target.IsColumnBreakpoint || target.Neighbours.GetEnumerator().MoveNext()) {
				statementHeader.Text = target.LineNumber + ":" + target.ColumnNumber + "   " + target.StatementText;
				statementHeader.Visibility = Visibility.Visible;
			}
			if (target.Condition == null)
				breakAction.IsChecked = true;
			else
				conditionalAction.IsChecked = true;
			hitCountCheck.IsChecked = target.HitCondition != null;
			logCheck.IsChecked = target.LogMessage != null;
			filterCheck.IsChecked = target.Filter != null;
			labelsCheck.IsChecked = target.Labels != null;
			// The other breakpoints, the one waited for first
			var others = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().Where(b => b != target && b.FileName != null)
				.Select(b => new WaitForItem(b)).ToList();
			waitFor.ItemsSource = others;
			waitFor.SelectedItem = others.FirstOrDefault(o => o.Breakpoint == target.WaitForBreakpoint);
			waitForCheck.IsChecked = waitFor.SelectedItem != null;
			waitForCheck.IsEnabled = others.Count > 0 || waitForCheck.IsChecked == true;
		}

		/// <summary>A breakpoint to wait for, as the list shows it.</summary>
		sealed class WaitForItem
		{
			public WaitForItem(BreakpointBookmark breakpoint) => Breakpoint = breakpoint;
			public BreakpointBookmark Breakpoint { get; }
			public override string ToString() => Breakpoint.LocationText + "   " + Breakpoint.StatementText;
		}

		void FilterChecked(object sender, RoutedEventArgs e)
		{
			if (filterCheck.IsChecked != true)
				((BreakpointBookmark)DataContext).Filter = null;
		}

		void LabelsChecked(object sender, RoutedEventArgs e)
		{
			if (labelsCheck.IsChecked != true)
				((BreakpointBookmark)DataContext).Labels = null;
		}

		void WaitForChecked(object sender, RoutedEventArgs e)
		{
			if (waitForCheck.IsChecked != true)
				((BreakpointBookmark)DataContext).WaitFor = null;
			else if (waitFor.SelectedItem == null && waitFor.Items.Count > 0)
				waitFor.SelectedIndex = 0;
		}

		void WaitForSelected(object sender, SelectionChangedEventArgs e)
		{
			if (waitForCheck.IsChecked == true && waitFor.SelectedItem is WaitForItem item)
				((BreakpointBookmark)DataContext).WaitFor = item.Breakpoint.EnsureKey();
		}

		public bool CloseWhenMouseMovesAway {
			get { return !IsKeyboardFocusWithin && !IsFocused; }
		}
		
		void TypeChecked(object sender, System.Windows.RoutedEventArgs e)
		{
			if (sender == breakAction)
				((BreakpointBookmark)DataContext).Condition = null;
			if (sender == conditionalAction && ((BreakpointBookmark)DataContext).Condition == null)
				((BreakpointBookmark)DataContext).Condition = "";
			// Chosen by the user: what is typed next is the condition, whose box is only now shown.
			if (sender == conditionalAction && IsOpen)
				Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(condition.FocusEditor));
		}

		void HitCountChecked(object sender, System.Windows.RoutedEventArgs e)
		{
			var bookmark = (BreakpointBookmark)DataContext;
			if (hitCountCheck.IsChecked == true) {
				if (bookmark.HitCondition == null)
					bookmark.HitCondition = "";
			} else {
				bookmark.HitCondition = null;
			}
		}

		void LogChecked(object sender, System.Windows.RoutedEventArgs e)
		{
			var bookmark = (BreakpointBookmark)DataContext;
			if (logCheck.IsChecked == true) {
				if (bookmark.LogMessage == null)
					bookmark.LogMessage = "logpoint hit";
			} else {
				bookmark.LogMessage = null;
			}
		}
	}
}