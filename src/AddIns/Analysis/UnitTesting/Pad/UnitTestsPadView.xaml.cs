using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using OpenDevelop.Extensibility;

namespace ICSharpCode.UnitTesting
{
	internal partial class UnitTestsPadView : UserControl
	{
		public UnitTestsPadView()
		{
			InitializeComponent();
		}

		// In the browser, not as a document: the pad may also float in a window without the workbench's link handler.
		void VsTestHelpClick(object sender, RoutedEventArgs e)
		{
			try {
				Process.Start(new ProcessStartInfo(VsTestNotice.HelpUrl) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) {
				AddInLog.Log.Warn("Could not open " + VsTestNotice.HelpUrl, ex);
			}
		}

		public TestTreeView TreeView => treeView;
		public Grid TreeHost => treeHost;
		public object Toolbar {
			set => toolbarHost.Content = value;
		}
	}
}
