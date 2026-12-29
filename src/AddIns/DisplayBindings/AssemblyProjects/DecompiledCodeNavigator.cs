#nullable enable
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project.Sdk;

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
			=> await FindImplementationAsync(assemblyFile, documentationId, cancellationToken).ConfigureAwait(false) is { } found
				&& await OpenAssemblies.NavigateToAsync(found.AssemblyFile, found.MetadataToken, null, cancellationToken).ConfigureAwait(false);

		public async Task<DecompiledSymbol?> FindSymbolAsync(string fileName, int line, int column, CancellationToken cancellationToken)
			=> OpenAssemblies.Items.FirstOrDefault(entry => entry.Project.Contains(fileName)) is { Assembly: var assembly }
				&& await assembly.FindTokenAsync(fileName, line, column, cancellationToken).ConfigureAwait(false) is { } token
				? new DecompiledSymbol(assembly.AssemblyFile, token) : null;

		public async Task<DecompiledSymbol?> FindSymbolAsync(string assemblyFile, string documentationId, CancellationToken cancellationToken)
			=> await FindImplementationAsync(assemblyFile, documentationId, cancellationToken).ConfigureAwait(false) is { } found
				? new DecompiledSymbol(found.AssemblyFile, found.MetadataToken) : null;

		/// <summary>Looks in the .NET that builds the projects, then in the one that runs the IDE.</summary>
		static Task<ImplementationFinder.Implementation?> FindImplementationAsync(string assemblyFile, string documentationId, CancellationToken cancellationToken)
			=> Task.Run(() => ImplementationFinder.Find(assemblyFile, documentationId,
				new[] { DotNetSdkService.SelectedSdkRootPath, Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..") }
					.Where(root => !string.IsNullOrEmpty(root)).Select(Path.GetFullPath).Distinct()), cancellationToken);
	}
}
