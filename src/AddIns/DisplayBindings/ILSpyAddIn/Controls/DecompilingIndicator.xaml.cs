// This file is NEW glue code written for OpenDevelop (not linked from the ILSpy submodule).
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit.AddIn;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>
	/// Covers a decompiled document while its code is being produced, with a moving progress bar and a
	/// Cancel button. A whole module can take minutes, and the document is empty until all of it is there.
	/// It appears only after a short delay, so a type that is ready at once does not make it flash.
	/// </summary>
	sealed partial class DecompilingIndicator : UserControl
	{
		readonly DispatcherTimer delay;

		public DecompilingIndicator(CodeEditor owner)
		{
			InitializeComponent();
			delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
			delay.Tick += delegate {
				delay.Stop();
				Visibility = Visibility.Visible;
				// Only while visible: https://github.com/icsharpcode/ILSpy/issues/593
				progressBar.IsIndeterminate = true;
			};
			// The editor is a grid whose rows and children change (split view, class browser): cover all of them.
			Grid.SetRowSpan(this, 100);
			Panel.SetZIndex(this, 1);
			owner.Children.Add(this);
		}

		/// <summary>The user pressed Cancel.</summary>
		public event EventHandler CancelRequested;

		public void Start()
		{
			if (Visibility != Visibility.Visible && !delay.IsEnabled)
				delay.Start();
		}

		public void Stop()
		{
			delay.Stop();
			progressBar.IsIndeterminate = false;
			Visibility = Visibility.Collapsed;
		}

		internal void Cancel() => CancelRequested?.Invoke(this, EventArgs.Empty);

		void CancelButton_Click(object sender, RoutedEventArgs e) => Cancel();
	}
}
