using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>
	/// Asks for an assembly and opens it: in the Projects pad, or in ILSpy's own tree in the standalone decompiler.
	/// </summary>
	public static class OpenAssemblyCommand
	{
		public static async Task RunAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			string? path = await extensibility.Shell().ShowOpenFileDialogAsync(new FileDialogOptions {
				Filters = new DialogFilters(
					new DialogFilter(".NET assemblies", ".dll", ".exe", ".winmd", ".wasm"),
					new DialogFilter("NuGet Packages", ".nupkg"),
					new DialogFilter("Portable Program Database", ".pdb"),
					new DialogFilter("All files", "*")),
			}, cancellationToken);
			if (path != null)
				await SD.MainThread.InvokeAsync(() => OpenAsync(path)).Unwrap();
		}

		/// <summary>Call it on the main thread.</summary>
		internal static Task OpenAsync(string path)
		{
			if (IlSpyMainMenus.Shown)
				return IlSpyWorkspaceHost.OpenAssemblyAsync(path);
			// The display bindings of the decompiler open assemblies, packages, .pdb and .wasm in the Projects pad.
			SD.FileService.OpenFile(FileName.Create(path));
			SD.Workbench.GetPad(ProjectsPad)?.BringPadToFront();
			return Task.CompletedTask;
		}

		const string ProjectsPad = "ICSharpCode.SharpDevelop.Services.ProjectBrowserPad";
	}
}
