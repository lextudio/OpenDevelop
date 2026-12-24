using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Opens links in a new tab. The files and folders of a page are its own, so no other program can show them.</summary>
sealed partial class TabOpener : ISystemOpener
{
	/// <remarks>The browser does not say whether a tab was opened when the tab must not know who opened it (noopener).</remarks>
	[JSImport("globalThis.open")]
	private static partial void Open(string address, string target, string features);

	public void OpenLink(string address)
	{
		if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https" or "mailto"))
			throw new InvalidOperationException($"A web page cannot open '{address}'.");
		Open(uri.AbsoluteUri, "_blank", "noopener");
	}

	public void OpenFile(string path) => throw new InvalidOperationException($"A web page has no other program for '{path}'.");

	public void OpenFolder(string path) => throw new InvalidOperationException($"A web page cannot show the folder '{path}' outside OpenDevelop.");
}
