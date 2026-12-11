// HTML Binding, written against OpenDevelop.Extensibility. It runs in the IDE process: it finds the server with the
// IDE's npm locator.

using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace HtmlBinding
{
	[Contribution]
	public sealed class HtmlExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.HtmlBinding", new Version(1, 0), "LeXtudio", "HTML Binding",
				"HTML syntax highlighting and LSP language service (vscode-html-language-server), see doc/technotes/html.md"),
			RequiresInProcessHosting = true,
		};

		/// <summary>HTML pages: highlighted, and served by vscode-html-language-server once it is found.</summary>
		[Contribution]
		public static FileType HtmlPages { get; } = new("Html", "HTML Files", ".htm", ".html") {
			UsesLanguageServer = true,
		};
	}

	/// <summary>Registers vscode-html-language-server at startup, when it is installed.</summary>
	[Contribution]
	public sealed class RegisterHtmlLanguageServerCommand : Command
	{
		static readonly System.Diagnostics.TraceSource Log = ExtensionLog.For(typeof(RegisterHtmlLanguageServerCommand).Assembly);

		public override CommandConfiguration CommandConfiguration => new("Register the HTML language server") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var status = HtmlLanguageServerStatus.Detect();
			if (status.Availability != HtmlLanguageServerAvailability.Available || status.ServerExecutable == null) {
				Log.Warn($"HTML language service unavailable ({status.Availability}). See {status.InstallDocumentation}.");
				return;
			}
			await Extensibility.Languages().RegisterLanguageServerAsync(
				new LanguageServerRegistration("html", new[] { ".html", ".htm" }, status.ServerExecutable, new[] { "--stdio" }), cancellationToken);
			Log.Debug("Registered HTML extensions with LanguageServiceRegistry.");
		}
	}
}
