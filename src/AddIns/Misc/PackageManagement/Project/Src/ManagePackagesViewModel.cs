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
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;

using ICSharpCode.PackageManagement.Scripting;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	public class ManagePackagesViewModel : ViewModelBase<ManagePackagesViewModel>, IDisposable
	{
		IThreadSafePackageManagementEvents packageManagementEvents;
		ManagePackagesUserPrompts userPrompts;
		PackagesViewModels packagesViewModels;
		ManagePackagesViewTitle viewTitle;
		string message;
		bool hasError;
		
		public ManagePackagesViewModel(
			PackagesViewModels packagesViewModels,
			ManagePackagesViewTitle viewTitle,
			IThreadSafePackageManagementEvents packageManagementEvents,
			ManagePackagesUserPrompts userPrompts)
		{
			this.packagesViewModels = packagesViewModels;
			this.viewTitle = viewTitle;
			this.packageManagementEvents = packageManagementEvents;
			this.userPrompts = userPrompts;
			
			packageManagementEvents.PackageOperationError += PackageOperationError;
			packageManagementEvents.PackageOperationsStarting += PackageOperationsStarting;
			PackageOperationGate.Changed += OperationGateChanged;
			PackageOperationProgress.Changed += OperationProgressed;
			
			packagesViewModels.ReadPackages();
		}
		
		public AvailablePackagesViewModel AvailablePackagesViewModel {
			get { return packagesViewModels.AvailablePackagesViewModel; }
		}
		
		public InstalledPackagesViewModel InstalledPackagesViewModel {
			get { return packagesViewModels.InstalledPackagesViewModel; }
		}
		
		public UpdatedPackagesViewModel UpdatedPackagesViewModel {
			get { return packagesViewModels.UpdatedPackagesViewModel; }
		}
		
		public RecentPackagesViewModel RecentPackagesViewModel {
			get { return packagesViewModels.RecentPackagesViewModel; }
		}

		public ResolvedDependenciesViewModel ResolvedDependenciesViewModel {
			get { return packagesViewModels.ResolvedDependenciesViewModel; }
		}
		
		/// <summary>A package operation is running: the dialog shows progress and locks the tabs (not Close).</summary>
		public bool IsBusy {
			get { return PackageOperationGate.IsBusy; }
		}

		public bool IsIdle {
			get { return !IsBusy; }
		}

		public bool CanCancel {
			get { return PackageOperationGate.CanCancel; }
		}

		public void CancelOperation()
		{
			PackageOperationGate.Cancel();
		}

		void OperationGateChanged(object sender, EventArgs e)
		{
			OnPropertyChanged(model => model.CanCancel);
			OnPropertyChanged(model => model.IsBusy);
			OnPropertyChanged(model => model.IsIdle);
			result = PackageOperationProgress.Result;
			OnStatusChanged();
		}

		string result = string.Empty; // of an operation that this dialog has seen
		string announcement = string.Empty;
		DispatcherTimer secondsTimer;

		void OperationProgressed(object sender, EventArgs e)
		{
			OnStatusChanged();
		}

		/// <summary>The line at the bottom: what the operation does, then what failed or what it did, until the next action.</summary>
		public string StatusText {
			get {
				if (IsBusy && PackageOperationGate.IsCancelling)
					return PackageManagementText.Get("Progress.Cancelling", "Cancelling...");
				if (IsBusy)
					return PackageOperationProgress.Step?.Describe(Environment.TickCount64) ?? string.Empty;
				return HasError ? Message ?? string.Empty : result;
			}
		}

		/// <summary>The same for a screen reader, without the seconds and the output of a restore.</summary>
		public string StatusAnnouncement {
			get { return IsBusy && !PackageOperationGate.IsCancelling ? PackageOperationProgress.Step?.Text ?? string.Empty : StatusText; }
		}

		/// <summary>The changes that are done.</summary>
		public int ProgressValue {
			get { return Math.Max(0, (PackageOperationProgress.Step?.Number ?? 0) - 1); }
		}

		/// <summary>The changes, and the restore after them.</summary>
		public int ProgressMaximum {
			get { return (PackageOperationProgress.Step?.Count ?? 0) + 1; }
		}

		public bool IsProgressUncounted {
			get { return IsBusy && PackageOperationProgress.Step is not { IsRestore: false }; }
		}

		void OnStatusChanged()
		{
			OnPropertyChanged(model => model.StatusText);
			OnPropertyChanged(model => model.IsProgressUncounted);
			OnPropertyChanged(model => model.ProgressMaximum);
			OnPropertyChanged(model => model.ProgressValue);
			if (announcement != StatusAnnouncement) {
				announcement = StatusAnnouncement;
				OnPropertyChanged(model => model.StatusAnnouncement);
			}
			if (IsBusy && PackageOperationProgress.Step is { IsRestore: true }) {
				if (secondsTimer == null) {
					secondsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
					secondsTimer.Tick += (sender, e) => OnPropertyChanged(model => model.StatusText);
				}
				secondsTimer.Start();
			} else {
				secondsTimer?.Stop();
			}
		}

		public string Title {
			get { return viewTitle.Title; }
		}
		
		public void Dispose()
		{
			packagesViewModels.Dispose();
			userPrompts.Dispose();
			
			PackageOperationGate.Changed -= OperationGateChanged;
			PackageOperationProgress.Changed -= OperationProgressed;
			secondsTimer?.Stop();
			packageManagementEvents.PackageOperationError -= PackageOperationError;
			packageManagementEvents.PackageOperationsStarting -= PackageOperationsStarting;
			packageManagementEvents.Dispose();
		}
		
		void PackageOperationError(object sender, PackageOperationExceptionEventArgs e)
		{
			ShowErrorMessage(e.Exception.Message);
		}
		
		void ShowErrorMessage(string message)
		{
			this.Message = message;
			this.HasError = true;
		}
		
		public string Message {
			get { return message; }
			set {
				message = value;
				OnPropertyChanged(model => model.Message);
			}
		}
		
		public bool HasError {
			get { return hasError; }
			set {
				hasError = value;
				OnPropertyChanged(model => model.HasError);
				OnStatusChanged();
			}
		}
		
		void PackageOperationsStarting(object sender, EventArgs e)
		{
			ClearMessage();
		}
		
		/// <summary>Another tab is shown: what failed or was done on the last one is over.</summary>
		public void TabChanged()
		{
			if (!IsBusy)
				ClearMessage();
		}

		void ClearMessage()
		{
			result = string.Empty;
			this.Message = null;
			this.HasError = false;
		}
	}
}
