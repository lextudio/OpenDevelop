using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Opens links in the browser. The IDE's files and folders are its own on Android: no other application can read them.</summary>
sealed class IntentOpener(Action<string> openLink) : ISystemOpener
{
	public void OpenLink(string address)
	{
		if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile)
			OpenFile(uri.LocalPath);
		else
			openLink(address);
	}

	public void OpenFile(string path) => throw new InvalidOperationException("Other applications cannot open the files of OpenDevelop on Android: " + path);

	public void OpenFolder(string path) => throw new InvalidOperationException("Android has no file manager for the folders of OpenDevelop: " + path);
}
