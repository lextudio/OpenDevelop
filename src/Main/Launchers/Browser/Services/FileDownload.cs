using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Browser;

/// <summary>The browser's own download (Page/wwwroot/save-file.js).</summary>
sealed partial class FileDownload : IFileDownload
{
	[JSImport("globalThis.shell.saveFile")]
	private static partial void Save(string name, [JSMarshalAs<JSType.MemoryView>] ArraySegment<byte> content);

	public void Download(string fileName, byte[] content) => Save(fileName, content);
}
