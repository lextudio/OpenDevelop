#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>Go To Definition for what has no source here: a type or member of a referenced assembly.</summary>
	public static class DecompiledSourceNavigation
	{
		/// <summary>Shows the decompiled code of the symbol at the offset. False when it is no symbol of an assembly, or nothing can show it.</summary>
		public static async Task<bool> GoToDefinitionAsync(IRoslynLanguageProtocol protocol, TextDocumentIdentifier document, int offset, CancellationToken cancellationToken = default)
		{
			if ((await protocol.RoslynMetadataSymbolAsync(document, offset, cancellationToken)).Value is not { } symbol)
				return false;
			foreach (var navigator in AddInTree.BuildItems<IDecompiledSourceNavigator>(IDecompiledSourceNavigator.AddInTreePath, null, false)) {
				try {
					if (await navigator.NavigateToSymbolAsync(symbol.AssemblyFile, symbol.DocumentationId, cancellationToken))
						return true;
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					LoggingService.Warn($"Could not show {symbol.DocumentationId} of {symbol.AssemblyFile}.", ex);
				}
			}
			return false;
		}
	}
}
