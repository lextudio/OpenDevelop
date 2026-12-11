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

	public class SentToFSharpInteractive
	{
		public void Run()
		{
			SD.Workbench.GetPad(typeof(FSharpInteractive)).BringPadToFront();
			FSharpInteractiveViewModel fsharpInteractive = FSharpInteractiveViewModel.Instance;
			if (fsharpInteractive.foundCompiler) {
				ITextEditor textEditor = SD.GetActiveViewContentService<ITextEditor>();
				if (textEditor != null) {
					if (textEditor.SelectionLength > 0) {
						fsharpInteractive.fsiProcess.StandardInput.WriteLine(textEditor.SelectedText);
					} else {
						var line = textEditor.Document.GetLineByNumber(textEditor.Caret.Line);
						fsharpInteractive.fsiProcess.StandardInput.WriteLine(textEditor.Document.GetText(line));
					}
					fsharpInteractive.fsiProcess.StandardInput.WriteLine(";;");
				}
			}
		}
	}
}
