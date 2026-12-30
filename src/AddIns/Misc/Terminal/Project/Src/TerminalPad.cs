using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Terminal
{
	/// <summary>The terminals; the behaviour lives in <see cref="TerminalPaneModel"/>.</summary>
	[Contribution]
	public sealed class TerminalPad : ToolWindow
	{
		/// <remarks>
		/// Not category "Main": View &gt; (pad list) would then list "Terminal" a second time next to View &gt; Terminal
		/// (<see cref="ShowTerminalCommand"/>, which also carries the shortcut and focuses the terminal).
		/// </remarks>
		public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:Terminal.View.Show}") {
			Placement = ToolWindowPlacement.Bottom,
			Icon = "Icons.16x16.Console",
			Category = "Terminal",
			AllowAutoCreation = false,
		};

		public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			TerminalPaneModel model = TerminalPaneModel.Instance;
			// The window is never empty; whoever showed it for a terminal of its own has started that one by now.
			if (TerminalWorkspace.StartDirectory != null || TerminalWorkspace.Started.IsCompleted)
				model.EnsureSession();
			else
				EnsureSessionAfterStartAsync(model).FireAndForget();
			return new WpfControlWrapper(model.Control) { InitiallyFocusedControl = model.Control };
		}

		/// <summary>
		/// With the IDE's own start the window comes back with the layout, before the solution named on the command line or the
		/// last one is opened, and the shell belongs into its folder. The dispatcher is idle a few times before that, so waiting
		/// for an idle moment is not enough. The IDE begins to open the solution right after it has run the startup commands.
		/// </summary>
		static async Task EnsureSessionAfterStartAsync(TerminalPaneModel model)
		{
			await TerminalWorkspace.Started.ConfigureAwait(false);
			await SD.MainThread.InvokeAsync(model.EnsureSession);
		}
	}
}
