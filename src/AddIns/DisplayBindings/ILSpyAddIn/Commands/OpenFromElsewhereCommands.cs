#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.Views;
using ICSharpCode.SharpDevelop;

using OpenDevelop.AssemblyProjects;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>File &gt; Open: assemblies picked in one of ILSpy's dialogs.</summary>
	public abstract class OpenFromDialogCommand : Command
	{
		private protected abstract string?[]? Choose();

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(async () => {
				foreach (string path in (Choose() ?? []).OfType<string>()) {
					// The program of a process can be native, as PowerShell's is; the IDE would open it as any other file.
					if (IlSpyMainMenus.Shown || await Task.Run(() => OpenAssemblies.IsAssembly(path), cancellationToken))
						await OpenAssemblyCommand.OpenAsync(path);
					else if (await Task.Run(() => SingleFileApp.IsBundle(path), cancellationToken))
						await OpenAssemblies.OpenModuleAsync(path, remember: true);
					else
						await Extensibility.Shell().ShowPromptAsync(StringParser.Parse("${res:AssemblyProjects.NoAssemblies}", new StringTagPair("Path", path)), PromptOptions.ErrorConfirm, cancellationToken);
				}
			}).Unwrap();
	}

	/// <summary>An assembly of the global assembly cache, which only Windows has.</summary>
	[Contribution]
	public sealed class OpenFromGacMenuCommand : OpenFromDialogCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.ClassBrowser.OpenAssemblyFromGAC}") {
			Placements = [CommandPlacement.KnownPlacements.FileOpenMenu],
			InsertAfter = "OpenDevelop.AssemblyProjects.OpenAssemblyCommand",
		};

		// Not in the constructor: the IDE knows the command only from here on.
		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			// The standalone decompiler has ILSpy's own entry.
			if (!OperatingSystem.IsWindows() || IlSpyMainMenus.Shown)
				SetVisibilityState(false);
			return Task.CompletedTask;
		}

		private protected override string?[]? Choose()
		{
			var dialog = new OpenFromGacDialog { Owner = DialogOwner.ActiveOr(SD.Workbench.MainWindow) };
			return dialog.ShowDialog() == true ? dialog.SelectedFileNames : null;
		}
	}

	/// <summary>Assemblies that a running .NET process has loaded.</summary>
	[Contribution]
	public sealed class OpenFromProcessCommand : OpenFromDialogCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.OpenFromProcess}") {
			Placements = [CommandPlacement.KnownPlacements.FileOpenMenu],
			InsertAfter = typeof(OpenFromGacMenuCommand).FullName,
		};

		private protected override string?[]? Choose()
		{
			var dialog = new OpenFromProcessDialog { Owner = DialogOwner.ActiveOr(SD.Workbench.MainWindow) };
			return dialog.ShowDialog() == true ? dialog.SelectedPaths : null;
		}
	}
}
