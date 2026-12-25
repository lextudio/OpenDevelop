using System.Threading;
using System.Threading.Tasks;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>
	/// Asks for an assembly and hands it to the real, hosted ILSpy (its pads: Assemblies/Search/Analyzer/Decompiled Code).
	/// Not as a document: the decompiler add-in opens those.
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
				await ICSharpCode.SharpDevelop.SD.MainThread.InvokeAsync(() => IlSpyWorkspaceHost.OpenAssemblyAsync(path)).Unwrap();
		}
	}
}
