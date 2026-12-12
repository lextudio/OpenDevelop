#nullable enable
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Nerdbank.Streams;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.Translations;

/// <summary>
/// The language server for gettext <c>.po</c>/<c>.pot</c> files, served through the new API's
/// <see cref="LanguageServerProvider"/>: the IDE connects its LSP client to the pipe this returns. Each connection is one
/// <see cref="PoLanguageServer"/> session.
/// </summary>
[Contribution]
public sealed class PoLanguageServerProvider : LanguageServerProvider
{
	public override LanguageServerProviderConfiguration LanguageServerProviderConfiguration => new("gettext",
		new[] { DocumentFilter.FromDocumentType(TranslationsExtension.Catalogues) }) {
		LanguageId = "po",
	};

	public override Task<IDuplexPipe?> CreateServerConnectionAsync(CancellationToken cancellationToken)
	{
		var (client, server) = FullDuplexStream.CreatePair();
		PoLanguageServer.Start(server);
		return Task.FromResult<IDuplexPipe?>(client.UsePipe());
	}
}
