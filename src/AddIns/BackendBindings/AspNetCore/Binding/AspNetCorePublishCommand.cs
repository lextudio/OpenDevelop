using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AspNetCore;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>An ASP.NET Core project's context menu: Publish to Folder (dotnet publish with a chosen profile).</summary>
	[Contribution]
	public sealed class AspNetCorePublishToFolderCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AspNetCore.PublishToFolder}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = AspNetCoreExtension.AspNetCoreProject,
			InsertAfter = "Clean project", InsertBefore = "CombineBuildGroupSeparator",
			Order = 1,
		};

		// On the main thread, which the awaits below come back to.
		public override System.Threading.Tasks.Task ExecuteCommandAsync(IClientContext context, System.Threading.CancellationToken cancellationToken)
			=> System.Threading.Tasks.TaskExtensions.Unwrap(SD.MainThread.InvokeAsync(() => RunAsync(context, cancellationToken)));

		async System.Threading.Tasks.Task RunAsync(IClientContext context, System.Threading.CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			// The project the menu was opened on.
			var project = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
			if (project == null) return;
			string projectDirectory = System.IO.Path.GetDirectoryName(project.Path);
			// dotnet publish builds the project: it runs the project's own MSBuild targets and tasks.
			if (!await Extensibility.Workspaces().IsTrustedForAsync(WorkspaceCapability.ExecuteBuild, cancellationToken)) {
				await shell.ShowPromptAsync(WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild), PromptOptions.WarningConfirm, cancellationToken);
				return;
			}
			var profile = PublishProfileDialog.Select(projectDirectory);
			if (profile == null) return;
			try {
				if (profile.SaveChanges) profile.Profile.Save();
				ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
				var command = AspNetCorePublishCommand.Create(project.Path, profile.Profile);
				// With the SDK that builds the project
				var ideProject = SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(p => FileUtility.IsEqualFileName(p.FileName, project.Path));
				var choice = DotNetSdkService.ResolveSdkForProject(ideProject) ?? throw new InvalidOperationException(ResourceService.GetString("Build.Sdk.NoneSelected"));
				using var runner = new ProcessRunner { WorkingDirectory = DirectoryName.Create(command.WorkingDirectory) };
				// Like a build: without the IDE's settings for its own MSBuild. They turn off the workloads, which a browser project needs
				foreach (string name in new[] { "DOTNET_ROOT(x86)", "DOTNET_MULTILEVEL_LOOKUP", "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBuildExtensionsPath32", "MSBuildExtensionsPath64",
					"MSBuildToolsPath", "MSBuildToolsVersion", "MSBuildEnableWorkloadResolver", "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBUILD_EXE_PATH" })
					runner.EnvironmentVariables.Remove(name);
				runner.EnvironmentVariables["DOTNET_ROOT"] = choice.Sdk.RootPath;
				runner.EnvironmentVariables["DOTNET_HOST_PATH"] = choice.Sdk.DotnetExecutablePath;
				var (executable, arguments) = VisualStudioBuildTools.GetProgram(choice, command.ArgumentList.ToArray(), runner.EnvironmentVariables);
				// It would write the same files in obj
				if (SD.GetService<IWorkspaceRestoreService>() is { } restore)
					await restore.WaitBeforeBuildAsync(cancellationToken);
				var exitCode = await runner.RunInOutputPadAsync(TaskService.BuildMessageViewCategory, executable, arguments.ToArray());
				if (exitCode == 0) {
					var output = AspNetCorePublishCommand.GetOutputDirectory(project.Path, profile.Profile);
					Directory.CreateDirectory(output);
					ShellOpener.Current.OpenFolder(output);
				} else {
					await shell.ShowPromptAsync(string.Format(ResourceService.GetString("AspNetCore.Publish.ExitCode"), exitCode), PromptOptions.ErrorConfirm, cancellationToken);
				}
			} catch (Exception ex) {
				await shell.ShowPromptAsync(string.Format(ResourceService.GetString("AspNetCore.Publish.Failed"), ex.Message), PromptOptions.ErrorConfirm, cancellationToken);
			}
		}
	}

	sealed class PublishProfileDialog : Window
	{
		readonly string projectDirectory;
		readonly ComboBox profiles = new() { MinWidth = 390, Margin = new Thickness(0, 0, 0, 8) };
		readonly TextBox output = new() { MinWidth = 350, Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 8) };
		readonly TextBox configuration = new() { Width = 120, Text = "Release", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 8) };
		readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap };
		readonly CheckBox saveChanges = new() { Content = ResourceService.GetString("AspNetCore.Publish.SaveChanges") };
		readonly AspNetCorePublishProfile[] savedProfiles;

		PublishProfileDialog(string projectDirectory)
		{
			this.projectDirectory = projectDirectory;
			savedProfiles = AspNetCorePublishCommand.LoadProfiles(projectDirectory).ToArray();
			Title = ResourceService.GetString("AspNetCore.Publish.Title");
			Owner = SD.Workbench.MainWindow;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ResizeMode = ResizeMode.NoResize;
			SizeToContent = SizeToContent.WidthAndHeight;
			ShowInTaskbar = false;
			var grid = new Grid { Margin = new Thickness(16), MinWidth = 560 };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			for (var i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			Add(grid, new TextBlock { Text = ResourceService.GetString("AspNetCore.Publish.Profile"), Margin = LabelMargin(), VerticalAlignment = VerticalAlignment.Center }, 0, 0);
			Add(grid, profiles, 0, 1, 2);
			Add(grid, new TextBlock { Text = ResourceService.GetString("AspNetCore.Publish.OutputFolder"), Margin = LabelMargin(), VerticalAlignment = VerticalAlignment.Center }, 1, 0);
			Add(grid, output, 1, 1);
			var browse = new Button { Content = ResourceService.GetString("Dialog.NewProject.Browse"), Margin = new Thickness(8, 0, 0, 8), Padding = new Thickness(10, 2, 10, 2), MinWidth = 80 };
			Add(grid, browse, 1, 2);
			Add(grid, new TextBlock { Text = ResourceService.GetString("SolutionConfiguration.Configuration"), Margin = LabelMargin(), VerticalAlignment = VerticalAlignment.Center }, 2, 0);
			Add(grid, configuration, 2, 1);
			details.Margin = new Thickness(0, 8, 0, 12); Add(grid, details, 3, 0, 3);
			saveChanges.Margin = new Thickness(0, 0, 0, 20); Add(grid, saveChanges, 4, 0, 3);
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
			var publish = new Button { Content = ResourceService.GetString("AspNetCore.Publish.Publish"), IsDefault = true, MinWidth = 85, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
			var cancel = new Button { Content = ResourceService.GetString("Global.CancelButtonText"), IsCancel = true, MinWidth = 85, Padding = new Thickness(14, 4, 14, 4) };
			buttons.Children.Add(cancel); buttons.Children.Add(publish); Add(grid, buttons, 5, 0, 3);
			Content = grid;
			profiles.Items.Add(ResourceService.GetString("AspNetCore.Publish.CustomFolder"));
			foreach (var profile in savedProfiles) profiles.Items.Add(profile.Name);
			profiles.SelectionChanged += (_, _) => LoadSelection();
			browse.Click += (_, _) => Browse();
			publish.Click += (_, _) => { if (string.IsNullOrWhiteSpace(output.Text)) { SD.MessageService.ShowError(ResourceService.GetString("AspNetCore.Publish.OutputFolderRequired")); return; } DialogResult = true; };
			profiles.SelectedIndex = savedProfiles.Length > 0 ? 1 : 0;
		}

		// The same distance below as the field beside it.
		static Thickness LabelMargin() => new(0, 0, 12, 8);

		static void Add(Grid grid, UIElement element, int row, int column, int columnSpan = 1)
		{
			Grid.SetRow(element, row); Grid.SetColumn(element, column); Grid.SetColumnSpan(element, columnSpan); grid.Children.Add(element);
		}

		void LoadSelection()
		{
			var selected = profiles.SelectedIndex > 0 ? savedProfiles[profiles.SelectedIndex - 1] : null;
			output.Text = selected?.PublishDirectory ?? Path.Combine(projectDirectory, "bin", "Release", "publish");
			configuration.Text = string.IsNullOrWhiteSpace(selected?.Configuration) ? "Release" : selected.Configuration;
			saveChanges.IsEnabled = selected != null;
			if (selected == null) saveChanges.IsChecked = false;
			details.Text = selected == null ? ResourceService.GetString("AspNetCore.Publish.OneTime")
				: string.Format(ResourceService.GetString("AspNetCore.Publish.Details"),
					string.IsNullOrEmpty(selected.TargetFramework) ? ResourceService.GetString("AspNetCore.Publish.ProjectDefault") : selected.TargetFramework,
					string.IsNullOrEmpty(selected.RuntimeIdentifier) ? ResourceService.GetString("AspNetCore.Publish.Portable") : selected.RuntimeIdentifier,
					selected.SelfContained ? ResourceService.GetString("Global.Yes") : ResourceService.GetString("Global.No"));
		}

		void Browse()
		{
			var selected = SD.FileService.BrowseForFolder(ResourceService.GetString("AspNetCore.Publish.ChooseOutputFolder"), Path.GetFullPath(output.Text, projectDirectory));
			if (!string.IsNullOrEmpty(selected)) { profiles.SelectedIndex = 0; output.Text = selected; }
		}

		PublishSelection CreateResult()
		{
			var selected = profiles.SelectedIndex > 0 ? savedProfiles[profiles.SelectedIndex - 1] : null;
			var profile = new AspNetCorePublishProfile { FilePath = selected?.FilePath ?? string.Empty, Name = selected?.Name ?? "Folder", PublishDirectory = output.Text, Configuration = configuration.Text,
				TargetFramework = selected?.TargetFramework ?? string.Empty, RuntimeIdentifier = selected?.RuntimeIdentifier ?? string.Empty,
				SelfContained = selected?.SelfContained == true, DeleteExistingFiles = selected?.DeleteExistingFiles == true };
			return new PublishSelection(profile, saveChanges.IsChecked == true && selected != null);
		}

		public static PublishSelection Select(string projectDirectory)
		{
			var dialog = new PublishProfileDialog(projectDirectory);
			return dialog.ShowDialog() == true ? dialog.CreateResult() : null;
		}
	}

	sealed record PublishSelection(AspNetCorePublishProfile Profile, bool SaveChanges);
}
