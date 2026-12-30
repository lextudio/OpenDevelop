using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	public partial class DotNetSdkOptions : OptionPanel
	{
		public DotNetSdkOptions()
		{
			InitializeComponent();
			if (!OperatingSystem.IsWindows())
				buildToolsGroup.Visibility = Visibility.Collapsed;
		}

		public override void LoadOptions()
		{
			base.LoadOptions();
			ApplyDiscoveredSdks(DotNetSdkService.DiscoverSdks());
			ApplyBuildTools(VisualStudioBuildTools.Find(refresh: true));
		}

		/// <summary>Keeps one busy indicator honest while a refresh can overtake a scan that is still running.</summary>
		readonly LoadTracker loadTracker = new LoadTracker();

		public override async Task LoadOptionsAsync(CancellationToken cancellationToken)
		{
			// PropertyService is UI-owned; snapshot its values before moving filesystem scans
			// to a worker thread.
			var customRoots = DotNetSdkService.CustomRoots.ToArray();
			int run = loadTracker.Begin();
			busyIndicator.IsBusy = true;
			try {
				var (discovered, visualStudios) = await Task.Run(() => (DotNetSdkService.DiscoverSdks(customRoots), VisualStudioBuildTools.Find(refresh: true)), cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				// The Refresh button can start another scan before this one finishes; only the newest result is shown.
				if (loadTracker.IsCurrent(run)) {
					ApplyDiscoveredSdks(discovered);
					ApplyBuildTools(visualStudios);
				}
			} finally {
				if (loadTracker.End(run))
					busyIndicator.IsBusy = false;
			}
		}

		public override bool SaveOptions()
		{
			var before = CurrentChoice();
			var selected = sdkListBox.SelectedItem as DotNetSdkInfo;
			// Selecting the entry that already represents "System" clears the stored override,
			// rather than pinning to that entry's exact root path - keeps the default meaning
			// "system SDK, whichever one that resolves to" even if the system SDK is later
			// upgraded/reinstalled at a slightly different path.
			DotNetSdkService.SelectedSdkRootPath =
				(selected == null || selected.Origin == DotNetSdkOrigin.System) ? string.Empty : selected.RootPath;
			// Nothing is shown while the first scan still runs; the settings then stay as they are.
			if (visualStudioListBox.SelectedItem is Tool tool) {
				VisualStudioBuildTools.BuildsDotNetProjects = visualStudioButton.IsChecked == true;
				VisualStudioBuildTools.SelectedRootPath = tool.IsAutomatic ? string.Empty : tool.RootPath;
			}
			if (CurrentChoice() != before)
				VisualStudioBuildTools.OnChanged();
			return base.SaveOptions();
		}

		static (string, bool, string) CurrentChoice()
			=> (DotNetSdkService.SelectedSdkRootPath, VisualStudioBuildTools.BuildsDotNetProjects, VisualStudioBuildTools.SelectedRootPath);

		/// <summary>A row of the list of Visual Studio installations.</summary>
		sealed record Tool(string Label, string RootPath, bool IsAutomatic);

		void ApplyBuildTools(System.Collections.Generic.IReadOnlyList<VisualStudioInstallation> installations)
		{
			if (!OperatingSystem.IsWindows())
				return;
			visualStudioButton.IsChecked = VisualStudioBuildTools.BuildsDotNetProjects;
			dotNetCliButton.IsChecked = !VisualStudioBuildTools.BuildsDotNetProjects;
			var newest = installations.FirstOrDefault();
			var tools = installations.Select(ToTool).ToList();
			tools.Insert(0, new Tool(newest == null ? StringParser.Parse("${res:DotNetSdk.BuildTools.AutomaticNone}")
				: string.Format(StringParser.Parse("${res:DotNetSdk.BuildTools.Automatic}"), newest.Name), newest?.RootPath, true));
			SelectTool(tools, VisualStudioBuildTools.SelectedRootPath);
		}

		static Tool ToTool(VisualStudioInstallation installation)
			=> new Tool(installation.Name + " (MSBuild " + installation.MSBuildVersion + (installation.HasCpp ? ", C++)" : ")"), installation.RootPath, false);

		void SelectTool(System.Collections.Generic.List<Tool> tools, string rootPath)
		{
			var selected = string.IsNullOrEmpty(rootPath) ? tools[0] : tools.FirstOrDefault(tool => !tool.IsAutomatic && DotNetSdkService.SameRoot(tool.RootPath, rootPath));
			if (selected == null) {
				// A folder of the user's own, or one that is gone: it stays selected, and a build says what is wrong with it.
				selected = VisualStudioBuildTools.Describe(rootPath) is { } own ? ToTool(own) : new Tool(System.IO.Path.GetFileName(rootPath.TrimEnd('\\', '/')), rootPath, false);
				tools.Add(selected);
			}
			visualStudioListBox.ItemsSource = tools;
			visualStudioListBox.SelectedItem = selected;
		}

		void addVisualStudioButtonClick(object sender, RoutedEventArgs e)
		{
			string path = SD.FileService.BrowseForFolder("${res:DotNetSdk.BuildTools.SelectFolder}", null);
			if (string.IsNullOrEmpty(path))
				return;
			if (VisualStudioBuildTools.Describe(path) is not { } installation) {
				SD.MessageService.ShowError(string.Format(StringParser.Parse("${res:Build.VisualStudio.NoMSBuild}"), path));
				return;
			}
			SelectTool(visualStudioListBox.Items.Cast<Tool>().ToList(), installation.RootPath);
		}

		void ApplyDiscoveredSdks(System.Collections.Generic.IReadOnlyList<DotNetSdkInfo> discovered, string preferredRoot = null)
		{
			sdkListBox.ItemsSource = discovered;

			string selectedRoot = preferredRoot ?? DotNetSdkService.SelectedSdkRootPath;
			DotNetSdkInfo toSelect = null;
			if (!string.IsNullOrEmpty(selectedRoot))
				toSelect = discovered.FirstOrDefault(s => string.Equals(s.RootPath, selectedRoot, System.StringComparison.OrdinalIgnoreCase));
			toSelect ??= discovered.FirstOrDefault(s => s.Origin == DotNetSdkOrigin.System);
			sdkListBox.SelectedItem = toSelect;

			UpdateSelectedSdkText();
		}

		void sdkListBoxSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
		{
			UpdateSelectedSdkText();
		}

		void UpdateSelectedSdkText()
		{
			var selected = sdkListBox.SelectedItem as DotNetSdkInfo;
			effectiveSdkText.Text = selected == null
				? StringParser.Parse("${res:DotNetSdk.NoneSelected}")
				: string.Format(StringParser.Parse("${res:DotNetSdk.Selected}"), selected.Label, selected.RootPath);
		}

		async void refreshButtonClick(object sender, RoutedEventArgs e)
		{
			await LoadOptionsAsync(CancellationToken.None);
		}

		async void addCustomPathButtonClick(object sender, RoutedEventArgs e)
		{
			string path = SD.FileService.BrowseForFolder(
				"${res:DotNetSdk.SelectFolder}", null);
			if (string.IsNullOrEmpty(path))
				return;
			if (!DotNetSdkService.TryDescribeCustomRoot(path, out var customSdk, out string error)) {
				SD.MessageService.ShowError(error);
				return;
			}

			DotNetSdkService.AddCustomRoot(customSdk.RootPath);
			var customRoots = DotNetSdkService.CustomRoots.ToArray();
			var discovered = await Task.Run(() => DotNetSdkService.DiscoverSdks(customRoots));
			ApplyDiscoveredSdks(discovered, customSdk.RootPath);
		}
	}
}
