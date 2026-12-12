using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace FSharpBinding
{
	/// <summary>The F# Interactive console.</summary>
	[Contribution]
	public sealed class FSharpInteractive : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration => new("F# Interactive") {
			Placement = ToolWindowPlacement.Bottom,
			Icon = "F#.ProjectIcon",
			AllowAutoCreation = false,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => FSharpInteractiveViewModel.Instance.Control, cancellationToken);
	}

	public static class SentToFSharpInteractive
	{
		/// <summary>Runs <paramref name="view"/>'s selection, or its caret's line, in F# Interactive (main thread).</summary>
		public static void Send(OpenDevelop.Extensibility.Editor.TextViewSnapshot view)
		{
			FSharpInteractiveViewModel fsharpInteractive = FSharpInteractiveViewModel.Instance;
			if (fsharpInteractive.foundCompiler && view != null) {
				string text = view.Selection.IsEmpty
					? view.Document.GetLineFromPosition(view.CaretOffset).Text
					: view.Selection.GetText(view.Document);
				fsharpInteractive.fsiProcess.StandardInput.WriteLine(text);
				fsharpInteractive.fsiProcess.StandardInput.WriteLine(";;");
			}
		}
	}
}
