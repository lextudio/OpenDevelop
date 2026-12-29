using System;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using ICSharpCode.SharpDevelop.Project;

namespace HtmlBinding;

public enum HtmlLanguageServerAvailability
{
	Available,
	NodeMissing,
	LanguageServerMissing
}

public sealed record HtmlLanguageServerStatus(
	HtmlLanguageServerAvailability Availability,
	string NodeExecutable,
	string ServerExecutable,
	string InstallDocumentation)
{
	public bool IsAvailable => Availability == HtmlLanguageServerAvailability.Available;

	public static HtmlLanguageServerStatus Detect()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		var server = NpmLanguageServerLocator.TryFindBinShim(
			"OD_HTML_LSP_BIN", "vscode-langservers-extracted", "vscode-html-language-server");
		var documentation = "doc/manuals/html-language-server.md";
		if (node == null) return new(HtmlLanguageServerAvailability.NodeMissing, null, server, documentation);
		if (server == null) return new(HtmlLanguageServerAvailability.LanguageServerMissing, node, null, documentation);
		return new(HtmlLanguageServerAvailability.Available, node, server, documentation);
	}

}
