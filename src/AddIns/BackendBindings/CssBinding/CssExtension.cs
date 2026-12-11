// CSS Binding, written against OpenDevelop.Extensibility. It runs in the IDE process: it finds the server with the
// IDE's npm locator.

using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace CssBinding
{
	[Contribution]
	public sealed class CssExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.CssBinding", new Version(1, 0), "LeXtudio", "CSS Binding",
				"CSS/SCSS/LESS syntax highlighting and LSP language service (vscode-css-language-server), see doc/technotes/css.md"),
			RequiresInProcessHosting = true,
		};

		/// <summary>Style sheets: highlighted, and served by vscode-css-language-server once it is found.</summary>
		[Contribution]
		public static FileType StyleSheets { get; } = new("Css", "Style Sheets", ".css", ".scss", ".less") {
			UsesLanguageServer = true,
		};
	}

	/// <summary>Registers vscode-css-language-server for the three dialects at startup, when it is installed.</summary>
	[Contribution]
	public sealed class RegisterCssLanguageServerCommand : Command
	{
		static readonly System.Diagnostics.TraceSource Log = ExtensionLog.For(typeof(RegisterCssLanguageServerCommand).Assembly);

		public override CommandConfiguration CommandConfiguration => new("Register the CSS language server") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var cssLsp = NpmLanguageServerLocator.TryFindBinShim(
				"OD_CSS_LSP_BIN", "vscode-langservers-extracted", "vscode-css-language-server");
			if (cssLsp == null) {
				Log.Info("CSS: vscode-css-language-server was not found; style sheets are highlighted only.");
				return;
			}
			// One binary serves all three dialects, but the server picks its parser from the LSP languageId sent in
			// textDocument/didOpen, not the file extension - so each extension gets its own registration (own
			// languageId, own LspLanguageService/child process).
			foreach (var (languageId, extension) in new[] { ("css", ".css"), ("scss", ".scss"), ("less", ".less") })
				await Extensibility.Languages().RegisterLanguageServerAsync(new LanguageServerRegistration(languageId, new[] { extension }, cssLsp, new[] { "--stdio" }), cancellationToken);
			Log.Debug("Registered CSS/SCSS/LESS extensions with LanguageServiceRegistry.");
		}
	}
}
