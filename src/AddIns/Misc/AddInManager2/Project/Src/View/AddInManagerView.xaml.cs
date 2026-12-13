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
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using ICSharpCode.AddInManager2.ViewModel;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.AddInManager2.View
{
	/// <summary>The AddIn Manager: its lists and their entries, shown in a Keystone dialog (<see cref="ShowAsync"/>).</summary>
	public partial class AddInManagerView : UserControl, IDisposable
	{
		public AddInManagerView()
		{
			InitializeComponent();
		}

		public AddInManagerViewModel ViewModel => DataContext as AddInManagerViewModel;

		/// <summary>Tools &gt; AddIn Manager: the manager as a modal dialog; <paramref name="showUpdates"/> opens it on the Updates list.</summary>
		public static async Task ShowAsync(OpenDevelopExtensibility extensibility, bool showUpdates, CancellationToken cancellationToken)
		{
			using var content = await WpfControlWrapper.CreateAsync(() => {
				var view = new AddInManagerView();
				if (showUpdates && view.ViewModel != null)
					view.ViewModel.UpdatedAddInsViewModel.IsExpandedInView = true;
				return view;
			}, cancellationToken);
			await extensibility.Shell().ShowDialogAsync(content, "%AddInManager.Title%", DialogOption.Close, cancellationToken);
		}

		public void Dispose()
		{
			(DataContext as AddInManagerViewModel)?.Dispose();
		}
	}
}
