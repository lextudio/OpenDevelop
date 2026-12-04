using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using ICSharpCode.Core;
using Microsoft.Win32;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using OpenDevelop.Chat.Views;

namespace OpenDevelop.Chat;

public sealed class ChatPad : AbstractPadContent
{
	static ChatPad? sharedInstance;
	readonly ChatSessionBrowserViewModel viewModel;
	readonly ChatSessionBrowserView view;
	readonly PropertyChangedEventHandler settingsChanged;

	public ChatPad()
	{
		sharedInstance ??= this;
		var registry = SD.GetRequiredService<IChatProviderRegistry>();
		viewModel = new ChatSessionBrowserViewModel(
			registry,
			SD.Clipboard.SetText,
			OpenInTerminalAsync,
			() => WorkspaceTrust.IsAllowed(TrustCapability.RunProgram),
			ChooseFolder);
		view = new ChatSessionBrowserView { DataContext = viewModel };
		settingsChanged = (_, e) => {
			if (e.PropertyName == nameof(ChatSessionBrowserViewModel.SelectedProvider))
				ChatSettings.Provider = viewModel.SelectedProvider?.Provider.Id ?? string.Empty;
			else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.AllProjects))
				ChatSettings.AllProjects = viewModel.AllProjects;
		};
		viewModel.PropertyChanged += settingsChanged;
		SD.ProjectService.CurrentSolutionChanged += ProjectServiceCurrentSolutionChanged;
		viewModel.InitializeWorkspace(GetWorkspaceDirectory(), ChatSettings.Provider, ChatSettings.AllProjects);
		_ = viewModel.CheckProviderAvailabilityAsync();
	}

	public static ChatPad? SharedInstance => sharedInstance;

	public override object Control => view;

	public override object InitiallyFocusedControl => view;

	public void Focus()
	{
		view.Focus();
	}

	public override void Dispose()
	{
		SD.ProjectService.CurrentSolutionChanged -= ProjectServiceCurrentSolutionChanged;
		viewModel.PropertyChanged -= settingsChanged;
		viewModel.Dispose();
		if (ReferenceEquals(sharedInstance, this))
			sharedInstance = null;
		base.Dispose();
	}

	void ProjectServiceCurrentSolutionChanged(object? sender, PropertyChangedEventArgs<ISolution> e)
	{
		viewModel.WorkspaceDirectory = GetWorkspaceDirectory();
		_ = viewModel.RefreshAsync();
	}

	static string GetWorkspaceDirectory()
	{
		var solutionDirectory = SD.ProjectService.CurrentSolution?.Directory?.ToString();
		if (!string.IsNullOrWhiteSpace(solutionDirectory))
			return solutionDirectory;
		var projectDirectory = SD.ProjectService.CurrentProject?.Directory?.ToString();
		if (!string.IsNullOrWhiteSpace(projectDirectory))
			return projectDirectory;
		return Environment.CurrentDirectory;
	}

	static string? ChooseFolder()
	{
		var last = ChatSettings.LastProjectFolder;
		var dialog = new OpenFolderDialog {
			Title = "New Project",
			InitialDirectory = !string.IsNullOrWhiteSpace(last) && Directory.Exists(last) ? last : GetWorkspaceDirectory(),
		};
		if (dialog.ShowDialog() != true)
			return null;
		ChatSettings.LastProjectFolder = dialog.FolderName;
		return dialog.FolderName;
	}

	static async Task OpenInTerminalAsync(ChatSessionLaunchInfo launchInfo)
	{
		var terminal = SD.Services.GetService(typeof(ITerminalHost)) as ITerminalHost
			?? throw new InvalidOperationException("The integrated Terminal add-in is unavailable.");
		await terminal.OpenTerminalAsync(new TerminalLaunchRequest {
			Executable = launchInfo.Executable,
			Arguments = launchInfo.Arguments,
			WorkingDirectory = launchInfo.WorkingDirectory,
			Title = launchInfo.Title,
			SessionKey = launchInfo.SessionKey,
		}).ConfigureAwait(true);
	}
}
