// DevFlow actions used by tests/OpenDevelop.IntegrationTests to drive the real "Manage NuGet
// Packages" dialog (ManagePackagesView) end-to-end: set the active package source to a local,
// offline feed, open the dialog, type into the real search box, trigger the real SearchCommand,
// and install via the real per-row AddPackageCommand - the same bindings the UI itself uses. See
// doc/technotes/integration-testing.md for the DevFlow action pattern.

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;

using ICSharpCode.SharpDevelop;
using ICSharpCode.PackageManagement.Scripting;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using NuGet;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	[DevFlowUIThread]
	public static class PackageManagementDevFlowActions
	{
		static ManagePackagesView currentView;

		[DevFlowAction("od.nuget.open-package-manager-console", Description = "Launch the real Package Manager Console entry point, which starts pwsh in the integrated Terminal and loads the package command script")]
		public static async Task<string> OpenPackageManagerConsoleAsync()
		{
			try {
				await PackageManagementConsolePad.OpenConsoleAsync();
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.nuget.sources", Description = "List the package sources the add-in offers for the open solution (the merged NuGet configuration hierarchy) and which one is active")]
		public static string Sources()
		{
			var repositories = PackageManagementServices.RegisteredPackageRepositories;
			return JsonSerializer.Serialize(new {
				sources = repositories.PackageSources.Select(source => new { name = source.Name, source = source.Source, isEnabled = source.IsEnabled }).ToArray(),
				active = repositories.ActivePackageSource?.Source
			});
		}

		[DevFlowAction("od.nuget.open-dialog", Description = "Open the real Manage NuGet Packages dialog (non-modally, so the DevFlow action returns immediately instead of blocking on ShowDialog())")]
		public static string OpenDialog()
		{
			currentView?.Close();
			currentView = new ManagePackagesView { Owner = SD.Workbench.MainWindow };
			// ShowDialog() would block this UI-thread-marshaled call until the window closes;
			// Show() keeps the dialog non-modal so later od.nuget.* calls can keep driving it.
			currentView.Show();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.nuget.close-dialog", Description = "Close the Manage NuGet Packages dialog opened by od.nuget.open-dialog")]
		public static string CloseDialog()
		{
			// Close EVERY ManagePackagesView, not just the one this class happens to be holding, and
			// report what actually happened instead of an unconditional success.
			//
			// The dialog is a real top-level window and the integration suite shares one application
			// instance, so one left open sits over the workbench and breaks every test that runs
			// after it. The previous version could leave one behind without saying so: it only ever
			// touched `currentView`, so a dialog opened through the real UI command - or one whose
			// reference was lost when a later OpenDialog replaced it - was never closed, and it
			// returned success = true even when it had closed nothing at all. A caller could not
			// tell the difference, which is exactly how a leak like this goes unnoticed.
			var views = System.Windows.Application.Current?.Windows
				.OfType<ManagePackagesView>()
				.ToArray() ?? Array.Empty<ManagePackagesView>();
			foreach (var view in views)
			{
				try
				{
					view.Close();
				}
				catch (Exception ex)
				{
					AddInLog.Log.Warn("od.nuget.close-dialog: closing a ManagePackagesView failed: " + ex.Message);
				}
			}
			currentView = null;

			var remaining = System.Windows.Application.Current?.Windows
				.OfType<ManagePackagesView>()
				.Count() ?? 0;
			return JsonSerializer.Serialize(new { success = remaining == 0, closed = views.Length, remaining });
		}

		/// <summary>The visible Manage Packages dialog: one opened by od.nuget.open-dialog, or by a real menu command.</summary>
		static ManagePackagesView OpenView()
		{
			return System.Windows.Application.Current?.Windows
				.OfType<ManagePackagesView>()
				.FirstOrDefault(candidate => candidate.IsVisible)
				?? (currentView?.IsVisible == true ? currentView : null);
		}

		static ManagePackagesViewModel CurrentViewModel()
		{
			return OpenView()?.DataContext as ManagePackagesViewModel;
		}

		[DevFlowAction("od.nuget.dialog-state", Description = "Report the title (<project or solution> - Manage Packages), selected tab and Updates query of the real Manage NuGet Packages dialog, including one opened by a Project Browser context-menu command")]
		public static string DialogState()
		{
			var view = System.Windows.Application.Current?.Windows
				.OfType<ManagePackagesView>()
				.FirstOrDefault(candidate => candidate.IsVisible)
				?? (currentView?.IsVisible == true ? currentView : null);
			return view == null
				? JsonSerializer.Serialize(new { open = false })
				: JsonSerializer.Serialize(new { open = true, title = (view.DataContext as ManagePackagesViewModel)?.Title, selectedTab = view.SelectedTabHeader, updatesSearchTerms = view.UpdatesSearchTerms, busy = PackageOperationGate.IsBusy, tabsEnabled = view.PackageTabs.IsEnabled, progressVisible = view.BusyProgress.Visibility == System.Windows.Visibility.Visible, status = view.StatusLine.Text, progress = view.BusyProgress.Value, progressMaximum = view.BusyProgress.Maximum, progressCounted = !view.BusyProgress.IsIndeterminate });
		}

		[DevFlowAction("od.nuget.set-search-text", Description = "Set the search box text in the currently open Manage NuGet Packages dialog's Available tab")]
		public static string SetSearchText(string text)
		{
			var vm = CurrentViewModel();
			if (vm == null)
				return JsonSerializer.Serialize(new { success = false, error = "No Manage NuGet Packages dialog is open (call od.nuget.open-dialog first)" });

			vm.AvailablePackagesViewModel.SearchTerms = text;
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.nuget.search", Description = "Execute the real SearchCommand on the Available tab (same command the Enter key/magnifier icon invoke)")]
		public static string Search()
		{
			var vm = CurrentViewModel();
			if (vm == null)
				return JsonSerializer.Serialize(new { success = false, error = "No Manage NuGet Packages dialog is open (call od.nuget.open-dialog first)" });

			vm.AvailablePackagesViewModel.SearchCommand.Execute(null);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.nuget.select-package", Description = "Select the package with the given Id in the Available tab's list of the open Manage NuGet Packages dialog, as a click on its row does, so the details pane shows it")]
		public static string SelectPackage(string packageId)
		{
			var view = OpenView();
			var vm = CurrentViewModel();
			if (view == null || vm == null)
				return JsonSerializer.Serialize(new { success = false, error = "No Manage NuGet Packages dialog is open (call od.nuget.open-dialog first)" });

			var package = vm.AvailablePackagesViewModel.PackageViewModels.FirstOrDefault(p => p.Id == packageId);
			if (package == null)
				return JsonSerializer.Serialize(new { success = false, error = $"No package '{packageId}' in the current search results" });

			var listBox = FindListBox(view, "allPackagesListBox");
			if (listBox == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Available tab's list box was not found" });
			listBox.SelectedItem = package;
			return JsonSerializer.Serialize(new { success = true });
		}

		static System.Windows.Controls.ListBox FindListBox(System.Windows.DependencyObject root, string name)
		{
			int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
			for (int i = 0; i < count; i++) {
				var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
				if (child is System.Windows.Controls.ListBox listBox && listBox.Name == name)
					return listBox;
				var found = FindListBox(child, name);
				if (found != null)
					return found;
			}
			return null;
		}

		static PackagesViewModel TabViewModel(string tab)
		{
			var vm = CurrentViewModel();
			if (vm == null)
				return null;
			switch (tab?.ToLowerInvariant()) {
				case "installed": return vm.InstalledPackagesViewModel;
				case "updates": return vm.UpdatedPackagesViewModel;
				case "available": return vm.AvailablePackagesViewModel;
				default: return null;
			}
		}

		[DevFlowAction("od.nuget.tab-read", Description = "Start reading the packages of one tab (installed, updates or available) of the open Manage NuGet Packages dialog, as selecting that tab does; poll od.nuget.tab-status until it is no longer reading")]
		public static string TabRead(string tab)
		{
			var tabViewModel = TabViewModel(tab);
			if (tabViewModel == null)
				return JsonSerializer.Serialize(new { success = false, error = "No open dialog or unknown tab '" + tab + "'" });
			tabViewModel.ReadPackages();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.nuget.tab-status", Description = "The state and rows (Id, Version, IsAdded, IsUpdateAvailable, Description) of one tab (installed, updates or available) of the open Manage NuGet Packages dialog")]
		public static string TabStatus(string tab)
		{
			var tabViewModel = TabViewModel(tab);
			if (tabViewModel == null)
				return JsonSerializer.Serialize(new { open = false });
			return JsonSerializer.Serialize(new {
				open = true,
				isReadingPackages = tabViewModel.IsReadingPackages,
				hasError = tabViewModel.HasError,
				errorMessage = tabViewModel.ErrorMessage,
				packages = tabViewModel.PackageViewModels.Select(p => new { id = p.Id, version = p.Version?.ToString(), isAdded = p.IsAdded, isUpdateAvailable = p.IsUpdateAvailable, description = p.Description }).ToArray()
			});
		}

		[DevFlowAction("od.nuget.tab-command", Description = "Run one row's command of a tab (installed, updates or available): command add (install or update, the row's own add/update button), remove (uninstall) or update-all (the tab's Update all button; the package Id must still name a row of the tab), for the package with the given Id; returns when the command returned, not when its background work finished")]
		public static string TabCommand(string tab, string packageId, string command)
		{
			var tabViewModel = TabViewModel(tab);
			if (tabViewModel == null)
				return JsonSerializer.Serialize(new { success = false, error = "No open dialog or unknown tab '" + tab + "'" });
			var package = tabViewModel.PackageViewModels.FirstOrDefault(p => p.Id == packageId);
			if (package == null)
				return JsonSerializer.Serialize(new { success = false, error = $"No package '{packageId}' in the {tab} tab" });
			System.Windows.Input.ICommand row = command == "remove" ? package.RemovePackageCommand : command == "add" ? package.AddPackageCommand : null;
			if (command == "update-all") {
				// The tab's own "Update all" button; any row of the tab will do as the target.
				row = tabViewModel.UpdateAllPackagesCommand;
			}
			if (row == null)
				return JsonSerializer.Serialize(new { success = false, error = "Unknown command '" + command + "'" });
			if (!row.CanExecute(null))
				return JsonSerializer.Serialize(new { success = false, error = $"'{command}' cannot execute for '{packageId}'" });
			row.Execute(null);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.nuget.status", Description = "Inspect the Available tab's current state: whether it's still searching, any error, and the result rows (Id/Version/IsAdded) as bound to the real PackageViewModels shown in the list")]
		public static string Status()
		{
			var vm = CurrentViewModel();
			if (vm == null)
				return JsonSerializer.Serialize(new { open = false });

			var available = vm.AvailablePackagesViewModel;
			return JsonSerializer.Serialize(new {
				open = true,
				isReadingPackages = available.IsReadingPackages,
				hasError = available.HasError,
				errorMessage = available.ErrorMessage,
				packages = available.PackageViewModels.Select(p => new {
					id = p.Id,
					version = p.Version?.ToString(),
					isAdded = p.IsAdded
				}).ToArray()
			});
		}

		[DevFlowAction("od.nuget.install", Description = "Execute the real per-row AddPackageCommand for the package with the given Id in the Available tab's results - the same command the row's Add button is bound to")]
		public static string Install(string packageId)
		{
			var vm = CurrentViewModel();
			if (vm == null)
				return JsonSerializer.Serialize(new { success = false, error = "No Manage NuGet Packages dialog is open (call od.nuget.open-dialog first)" });

			var package = vm.AvailablePackagesViewModel.PackageViewModels.FirstOrDefault(p => p.Id == packageId);
			if (package == null)
				return JsonSerializer.Serialize(new { success = false, error = $"No package '{packageId}' in the current search results" });
			if (!package.AddPackageCommand.CanExecute(null))
				return JsonSerializer.Serialize(new { success = false, error = $"AddPackageCommand.CanExecute returned false for '{packageId}' (already added/managed?)" });

			package.AddPackageCommand.Execute(null);
			return JsonSerializer.Serialize(new { success = true });
		}
	}
}
