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
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ICSharpCode.PackageManagement
{
	public partial class ManagePackagesView : Window, IManagePackagesView
	{
		bool disposed;

		public ManagePackagesView()
		{
			InitializeComponent();
			MinWidth = Math.Max(MinWidth, Math.Min(WidthOfTabRow(PackageTabs) + WindowFrame, SystemParameters.WorkArea.Width));
			Width = Math.Max(Width, MinWidth);
			Closed += (sender, e) => Dispose();
			if (DataContext is ManagePackagesViewModel viewModel)
				viewModel.PropertyChanged += AnnounceStatus;
		}

		/// <summary>The borders of the window, with some room for those of other systems.</summary>
		const double WindowFrame = 24;

		/// <summary>
		/// The width that all tabs need beside each other: it depends on the language and the font. In a narrower window they
		/// stand in two rows, which change their places when a tab is selected.
		/// </summary>
		public static double WidthOfTabRow(TabControl tabs)
		{
			tabs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return tabs.Items.OfType<TabItem>().FirstOrDefault() is { } first && VisualTreeHelper.GetParent(first) is UIElement row
				? Math.Ceiling(row.DesiredSize.Width)
				: 0;
		}

		void AnnounceStatus(object sender, PropertyChangedEventArgs e)
		{
			// UI Automation does not notice by itself that the text of a live region has changed.
			if (e.PropertyName == nameof(ManagePackagesViewModel.StatusAnnouncement) && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
				UIElementAutomationPeer.CreatePeerForElement(StatusLine)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
		}

		void PackageTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			// The lists and boxes inside the tabs raise the same event.
			if (e.OriginalSource == PackageTabs)
				(DataContext as ManagePackagesViewModel)?.TabChanged();
		}

		void CancelButton_Click(object sender, RoutedEventArgs e)
		{
			(DataContext as ManagePackagesViewModel)?.CancelOperation();
		}

		protected override void OnPreviewKeyDown(KeyEventArgs e)
		{
			// While an operation runs, Escape means the operation and never the dialog.
			if (e.Key == Key.Escape && DataContext is ManagePackagesViewModel { IsBusy: true } viewModel) {
				viewModel.CancelOperation();
				e.Handled = true;
			}
			base.OnPreviewKeyDown(e);
		}

		void CloseButton_Click(object sender, RoutedEventArgs e)
		{
			// IsCancel assigns DialogResult, which only works for ShowDialog(). DevFlow drives
			// this same view with Show(), so use Close() to support both modal and non-modal hosts.
			Close();
		}

		/// <summary>Shows the Updates view filtered to one package reference from Solution Explorer.</summary>
		public void ShowUpdatesFor(string packageId)
		{
			if (string.IsNullOrWhiteSpace(packageId))
				return;
			PackageUpdatesTab.IsSelected = true;
			var viewModel = DataContext as ManagePackagesViewModel;
			if (viewModel == null)
				return;
			viewModel.UpdatedPackagesViewModel.SearchTerms = packageId;
			viewModel.UpdatedPackagesViewModel.SearchCommand.Execute(null);
		}

		public string SelectedTabHeader => PackageUpdatesTab.IsSelected ? PackageUpdatesTab.Header?.ToString() : null;

		public string UpdatesSearchTerms => (DataContext as ManagePackagesViewModel)?.UpdatedPackagesViewModel.SearchTerms;
		
		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			var viewModel = DataContext as ManagePackagesViewModel;
			viewModel?.Dispose();
		}
	}
}
