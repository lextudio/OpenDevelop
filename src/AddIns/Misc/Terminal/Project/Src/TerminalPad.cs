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
			model.EnsureSession();
			return new WpfControlWrapper(model.Control) { InitiallyFocusedControl = model.Control };
		}
	}
}
