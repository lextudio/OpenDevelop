using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace FSharpBinding
{
	/// <summary>F# Interactive: <c>dotnet fsi</c> in the Terminal pad.</summary>
	public sealed class FSharpInteractive : InteractiveShell
	{
		public static FSharpInteractive Instance { get; } = new();

		public override string Name => "F# Interactive";

		protected override IReadOnlyList<string> Arguments => ["fsi"];

		/// <summary>It runs what it has when a line ends with ";;".</summary>
		protected override string ToEntry(string code)
		{
			string lastLine = code[(code.LastIndexOf('\n') + 1)..];
			if (!code.EndsWith(";;"))
				code += lastLine.Contains("//") ? "\n;;" : ";;";
			return code.Replace('\n', '\r');
		}
	}

	/// <summary>View &gt; F# Interactive.</summary>
	[Contribution]
	public sealed class ShowFSharpInteractiveCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("F# Interactive") {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu],
			InsertBefore = "ViewItemsSeparator",
			Icon = "F#.ProjectIcon",
			Order = 20,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Alt, "F"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => FSharpInteractive.Instance.ShowAsync().FireAndForget());
	}

	/// <summary>Runs the selection, or the caret's line, of an F# file in F# Interactive.</summary>
	[Contribution]
	public sealed class SendToFSharpInteractiveCommand : Command
	{
		static readonly ActivationConstraint FSharpFile = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)\.(fs|fsi|fsx)$");

		public override CommandConfiguration CommandConfiguration => new("${res:Edit.SendToFSharpInteractive}") {
			Placements = [CommandPlacement.KnownPlacements.EditMenu, CommandPlacement.KnownPlacements.EditorContextMenu],
			Shortcut = new CommandShortcut(ModifierKey.Alt, "Enter"),
			VisibleWhen = FSharpFile,
			EnabledWhen = FSharpFile,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				if (SD.GetActiveViewContentService<ITextEditor>() is { } editor)
					FSharpInteractive.Instance.ExecuteAsync(editor).FireAndForget();
			});
	}
}
