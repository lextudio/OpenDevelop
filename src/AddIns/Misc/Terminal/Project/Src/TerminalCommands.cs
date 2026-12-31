using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.Terminal
{
	/// <summary>A button of the Terminal pad's toolbar, acting on the pad's active terminal.</summary>
	public abstract class TerminalToolBarCommand : Command
	{
		private protected abstract void Run(TerminalPaneModel pad);

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				if (TerminalPaneModel.Instance is { } pad)
					Run(pad);
			});
	}

	[Contribution]
	public sealed class NewTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.New}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.Add",
			Order = 1,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.StartSession();
	}

	[Contribution]
	public sealed class SplitTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.Split}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.SplitScreenVertically",
			Order = 2,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.StartSplit();
	}

	[Contribution]
	public sealed class SplitTerminalVerticalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.SplitVertical}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.SplitWindowHorizontal",
			Order = 3,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.StartSplit(TerminalSplitOrientation.Vertical);
	}

	[Contribution]
	public sealed class KillTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.Kill}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.Delete",
			Order = 4,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.KillActive();
	}

	[Contribution]
	public sealed class ClearTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.Clear}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.ClearWindowContent",
			Order = 5,
			SeparatorBefore = true,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.ClearActive();
	}

	[Contribution]
	public sealed class FindTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.Find}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.Search",
			Order = 6,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.ShowFind();
	}

	[Contribution]
	public sealed class CopyTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Copy}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.Copy",
			Order = 7,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.CopySelection();
	}

	[Contribution]
	public sealed class PasteTerminalCommand : TerminalToolBarCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Paste}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.Paste",
			Order = 8,
		};

		private protected override void Run(TerminalPaneModel pad) => pad.Paste();
	}

	/// <summary>Opens Tools &gt; Options (where the Terminal page is).</summary>
	[Contribution]
	public sealed class TerminalSettingsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.Toolbar.Options}") {
			Placements = [TerminalExtension.ToolBar],
			Icon = "Icons.16x16.Settings",
			Order = 9,
			SeparatorBefore = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ExecuteCommandAsync(IdeCommand.ShowOptions, cancellationToken);
	}

	/// <summary>Edit menu and editor context menu: run the selection (or the caret's line) in the active terminal.</summary>
	[Contribution]
	public sealed class SendToTerminalCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Terminal.SendTo}") {
			Placements = [CommandPlacement.KnownPlacements.EditMenu, CommandPlacement.KnownPlacements.EditorContextMenu],
			// Enabled while a document is active; the command itself does nothing without a text editor.
			EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, ".+"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => TerminalEditorBridge.SendActiveEditorTextAsync().FireAndForget());
	}

	/// <summary>A View menu command, above the pad list.</summary>
	public abstract class TerminalViewMenuCommand : Command
	{
		protected abstract string DisplayName { get; }
		protected virtual CommandShortcut? Shortcut => null;
		protected virtual string? Icon => null;
		protected abstract int Order { get; }
		protected abstract void Run();

		public override CommandConfiguration CommandConfiguration => new(DisplayName) {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu],
			InsertBefore = "ViewItemsSeparator",
			Shortcut = Shortcut,
			Icon = Icon,
			Order = Order,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(Run);
	}

	/// <summary>View &gt; Terminal (Ctrl+`): shows the pad and puts the keyboard in the active terminal.</summary>
	[Contribution]
	public sealed class ShowTerminalCommand : TerminalViewMenuCommand
	{
		protected override string DisplayName => "${res:Terminal.View.Show}";
		protected override CommandShortcut? Shortcut => new(ModifierKey.Control, "OemTilde");
		protected override string? Icon => "Icons.16x16.Console";
		protected override int Order => 11;

		protected override void Run()
		{
			TerminalWorkspace.ShowAsync(activate: true).ContinueWith(_ => {
				// The window stays empty when it was first shown in Restricted Mode.
				TerminalPaneModel.Current?.EnsureSession();
				TerminalPaneModel.Current?.View?.Focus();
			}, TaskScheduler.FromCurrentSynchronizationContext()).FireAndForget();
		}
	}

	/// <summary>View &gt; New Terminal (Ctrl+Shift+`).</summary>
	[Contribution]
	public sealed class NewTerminalFromMenuCommand : TerminalViewMenuCommand
	{
		protected override string DisplayName => "${res:Terminal.View.New}";
		protected override CommandShortcut? Shortcut => new(ModifierKey.Control | ModifierKey.Shift, "OemTilde");
		protected override int Order => 12;

		protected override void Run()
		{
			TerminalWorkspace.ShowAsync(activate: true).FireAndForget();
			TerminalPaneModel.Instance.StartSession();
		}
	}

	[Contribution]
	public sealed class NextTerminalCommand : TerminalViewMenuCommand
	{
		protected override string DisplayName => "${res:Terminal.View.Next}";
		protected override int Order => 13;
		protected override void Run() => TerminalPaneModel.Current?.ActivateRelative(1);
	}

	[Contribution]
	public sealed class PreviousTerminalCommand : TerminalViewMenuCommand
	{
		protected override string DisplayName => "${res:Terminal.View.Previous}";
		protected override int Order => 14;
		protected override void Run() => TerminalPaneModel.Current?.ActivateRelative(-1);
	}

	[Contribution]
	public sealed class RenameTerminalCommand : TerminalViewMenuCommand
	{
		protected override string DisplayName => "${res:Terminal.View.Rename}";
		protected override int Order => 15;

		protected override void Run() { }

		// The prompt is the new API's; the terminal model belongs to the main thread.
		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? current = await SD.MainThread.InvokeAsync(() => {
				var pad = TerminalPaneModel.Current;
				return pad?.ActivePane == null ? null : TerminalPaneModel.Name(pad.ActivePane) ?? "";
			});
			if (current == null)
				return;
			string? name = await Extensibility.Shell().ShowPromptAsync(StringParser.Parse("${res:Terminal.Rename.Prompt}"),
				new InputPromptOptions { DefaultText = current, Title = StringParser.Parse("${res:Terminal.Rename.Title}") }, cancellationToken);
			if (name != null)
				await SD.MainThread.InvokeAsync(() => TerminalPaneModel.Current?.RenameActive(name));
		}
	}

	/// <summary>Lets the shell open terminals in a folder (Project Browser "Open in Terminal").</summary>
	sealed class TerminalHost : ITerminalHost
	{
		public async Task OpenTerminalAsync(string workingDirectory)
		{
			// The window starts a terminal when it shows and has none; the requested one is there by then.
			await TerminalWorkspace.ShowAsync(activate: true);
			TerminalPaneModel pad = TerminalPaneModel.Instance;
			await pad.NewSessionAsync(null, workingDirectory);
		}

		public async Task OpenTerminalAsync(TerminalLaunchRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			if (string.IsNullOrWhiteSpace(request.Executable))
				throw new ArgumentException("A terminal launch request requires an executable.", nameof(request));
			await TerminalWorkspace.ShowAsync(request.Activate);
			TerminalPaneModel pad = TerminalPaneModel.Instance;
			if (!string.IsNullOrWhiteSpace(request.SessionKey) && pad.ActivateSession(request.SessionKey, request.Activate))
				return;
			await pad.NewSessionAsync(request.Executable, request.WorkingDirectory, request.Arguments, request.Environment, request.Title, request.SessionKey, request.Starter, request.Activate);
		}

		public bool SendText(string sessionKey, string text) => TerminalPaneModel.Current?.SendToSession(sessionKey, text) == true;

		public async Task<int?> StartProgramAsync(TerminalLaunchRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			if (string.IsNullOrWhiteSpace(request.Executable))
				throw new ArgumentException("A terminal launch request requires an executable.", nameof(request));
			await TerminalWorkspace.ShowAsync(activate: true);
			var pane = await TerminalPaneModel.Instance.NewSessionAsync(request.Executable, request.WorkingDirectory, request.Arguments, request.Environment, request.Title, request.SessionKey, request.Starter, outputReceived: request.OutputReceived);
			pane?.View.SetUsersProgram();
			return pane?.Session?.Pid;
		}
	}

	public sealed class RegisterTerminalServicesCommand
	{
		public void Run() => SD.Services.AddService(typeof(ITerminalHost), new TerminalHost());
	}

}
