#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>In a decompiled file: the IL of the type or member at the caret.</summary>
	[Contribution]
	public sealed class ShowIlCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.ShowIL}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			// The IDE's own key (ShellContextKey.ActiveDocumentState): it knows which files are decompiled.
			VisibleWhen = ActivationConstraint.ClientContext("OpenDevelop.ActiveDocumentState", "(^|;)decompiled(;|$)"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => ShowAsync(false, cancellationToken);

		internal static async Task ShowAsync(bool withCSharp, CancellationToken cancellationToken)
		{
			var (file, line) = await SD.MainThread.InvokeAsync(() => SD.GetActiveViewContentService<ITextEditor>() is { } editor
				? (editor.FileName?.ToString(), editor.Caret.Line) : default);
			if (OpenAssemblies.Items.FirstOrDefault(entry => entry.Project.Contains(file)) is not { Assembly: var assembly }
				// The end of the line: a member is found by its name, and the caret may be on the modifiers before it.
				|| await assembly.FindTokenAsync(file!, line, int.MaxValue, cancellationToken).ConfigureAwait(false) is not { } token
				|| await IlCode.EnsureFileAsync(assembly, token, withCSharp, cancellationToken).ConfigureAwait(false) is not { } path)
				return;
			await SD.MainThread.InvokeAsync(() => SD.FileService.OpenFile(FileName.Create(path)));
		}
	}

	/// <summary>In a decompiled file: ILSpy's "IL with C#" of the type or member at the caret.</summary>
	[Contribution]
	public sealed class ShowIlWithCSharpCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.ShowILWithCSharp}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			VisibleWhen = ActivationConstraint.ClientContext("OpenDevelop.ActiveDocumentState", "(^|;)decompiled(;|$)"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => ShowIlCommand.ShowAsync(true, cancellationToken);
	}
}
