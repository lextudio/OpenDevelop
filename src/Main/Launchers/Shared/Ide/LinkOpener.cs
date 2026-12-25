using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Ide;

/// <summary>Opens links in the browser. On a tablet the IDE's files and folders are its own: no other application can read them.</summary>
/// <param name="system">The name of the platform, for the messages.</param>
sealed class LinkOpener(Action<string> openLink, string system) : ISystemOpener
{
	public void OpenLink(string address)
	{
		if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile)
			OpenFile(uri.LocalPath);
		else
			openLink(address);
	}

	public void OpenFile(string path) => throw new InvalidOperationException($"Other applications cannot open the files of OpenDevelop on {system}: {path}");

	public void OpenFolder(string path) => throw new InvalidOperationException($"{system} has no file manager for the folders of OpenDevelop: {path}");
}
