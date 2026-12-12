using System.Threading;
using System.Threading.Tasks;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>
	/// File &gt; Open &gt; Assembly: asks for an assembly and opens it as a document, which AssemblyDisplayBinding
	/// hands to the real, hosted ILSpy (its pads: Assemblies/Search/Analyzer/Decompiled Code).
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
				await extensibility.Documents().OpenDocumentAsync(path, cancellationToken);
		}
	}
}
