#nullable enable
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>Shows the code of a stack frame without source, and of a referenced type or member (Go To Definition).</summary>
	public sealed class DecompiledCodeNavigator : IDecompiledSourceNavigator
	{
		public async Task<string?> NavigateAsync(string assemblyPath, string typeFullName, int methodToken, int ilOffset)
		{
			if (!File.Exists(assemblyPath) || !await OpenAssemblies.NavigateToAsync(assemblyPath, methodToken, ilOffset < 0 ? null : ilOffset).ConfigureAwait(false))
				return null;
			return await SD.MainThread.InvokeAsync(() => SD.Workbench.ActiveViewContent?.PrimaryFileName?.ToString());
		}

		public async Task<bool> NavigateToSymbolAsync(string assemblyFile, string documentationId, CancellationToken cancellationToken)
			=> await Task.Run(() => ImplementationFinder.Find(assemblyFile, documentationId), cancellationToken).ConfigureAwait(false) is { } found
				&& await OpenAssemblies.NavigateToAsync(found.AssemblyFile, found.MetadataToken, null, cancellationToken).ConfigureAwait(false);
	}
}
