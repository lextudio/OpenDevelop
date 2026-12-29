#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>Go To Definition for what has no source here: a type or member of a referenced assembly.</summary>
	public static class DecompiledSourceNavigation
	{
		/// <summary>Shows the decompiled code of the symbol at the offset. False, and a line in the status bar, when it is no symbol of an assembly, or nothing can show it.</summary>
		public static async Task<bool> GoToDefinitionAsync(IRoslynLanguageProtocol protocol, TextDocumentIdentifier document, int offset, CancellationToken cancellationToken = default)
		{
			if ((await protocol.RoslynMetadataSymbolAsync(document, offset, cancellationToken)).Value is { } symbol
			    && await AskAsync(navigator => navigator.NavigateToSymbolAsync(symbol.AssemblyFile, symbol.DocumentationId, cancellationToken), symbol.DocumentationId))
				return true;
			SD.MainThread.InvokeAsyncAndForget(() => SD.StatusBar.SetMessage(StringParser.Parse("${res:SharpDevelop.LanguageServer.NothingFound}")));
			return false;
		}

		/// <summary>
		/// The type or member whose name the caret of the active document is on, found as Go To Definition finds it; elsewhere the one the caret is
		/// in. Null when the document is not decompiled code.
		/// </summary>
		public static async Task<DecompiledSymbol?> FindSymbolAtCaretAsync(CancellationToken cancellationToken)
		{
			var (file, text, offset, line) = await SD.MainThread.InvokeAsync(() => SD.GetActiveViewContentService<ITextEditor>() is { } editor
				? (editor.FileName?.ToString(), editor.Document.Text, editor.Caret.Offset, editor.Caret.Line) : default);
			if (Project.ReadOnlyProjects.Find(file)?.DecompiledFrom == null)
				return null;
			if (SD.GetService<LanguageServiceRegistry>()?.TryGetProtocol(file!, out var protocol) == true) {
				var document = new TextDocumentIdentifier(file!);
				await protocol.TextDocumentDidChangeAsync(document, text!, cancellationToken).ConfigureAwait(false);
				foreach (var target in (await protocol.TextDocumentDefinitionAsync(document, offset, cancellationToken).ConfigureAwait(false)).Value) {
					if (await DeclaredAtAsync(target.FileName, target.Position.Line, target.Position.Column).ConfigureAwait(false) is { } declared)
						return declared;
				}
				if ((await protocol.RoslynMetadataSymbolAsync(document, offset, cancellationToken).ConfigureAwait(false)).Value is { } symbol)
					return await AskAsync(navigator => navigator.FindSymbolAsync(symbol.AssemblyFile, symbol.DocumentationId, cancellationToken), symbol.DocumentationId).ConfigureAwait(false);
			}
			// The end of the line: a member is found by its name, and the caret may be on the modifiers before it.
			return await DeclaredAtAsync(file!, line, int.MaxValue).ConfigureAwait(false);

			Task<DecompiledSymbol?> DeclaredAtAsync(string fileName, int atLine, int column)
				=> AskAsync(navigator => navigator.FindSymbolAsync(fileName, atLine, column, cancellationToken), fileName);
		}

		/// <summary>The first navigator's answer that is not false or null.</summary>
		static async Task<T?> AskAsync<T>(Func<IDecompiledSourceNavigator, Task<T>> ask, string about)
		{
			foreach (var navigator in AddInTree.BuildItems<IDecompiledSourceNavigator>(IDecompiledSourceNavigator.AddInTreePath, null, false)) {
				try {
					if (await ask(navigator).ConfigureAwait(false) is { } answer && !Equals(answer, default(T)))
						return answer;
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					LoggingService.Warn($"The decompiler has no answer about {about}.", ex);
				}
			}
			return default;
		}
	}
}
