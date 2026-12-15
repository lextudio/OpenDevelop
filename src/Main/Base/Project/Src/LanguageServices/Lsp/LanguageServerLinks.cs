#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	/// <summary>Follows a link a language server found in a document: a file opens in the editor, a web page in the browser.</summary>
	public static class LanguageServerLinks
	{
		public static async Task<bool> OpenAsync(ILanguageServerFeatures features, DocumentLink link)
		{
			var target = await features.ResolveDocumentLinkAsync(link, CancellationToken.None);
			if (string.IsNullOrEmpty(target))
				return false;
			TextPosition? position = null;
			if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.IsFile) {
				// file:///name#12 or #L12,5
				var fragment = uri.Fragment.TrimStart('#').TrimStart('L').Split(',');
				if (int.TryParse(fragment[0], out int line))
					position = new TextPosition(line, fragment.Length > 1 && int.TryParse(fragment[1], out int column) ? column : 1);
				target = uri.LocalPath;
			}
			return LspUserInterface.Open(target, external: false, position);
		}
	}
}
