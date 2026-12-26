using System.IO;
using Foundation;
using OpenDevelop.Launchers.iPad;
using ProGPU.Wpf.Interop;

namespace LibreWPF.Hosting;

/// <summary>
/// The launcher's part of OpenAvalon's file dialogs: the IDE shows its own ones and reaches the folders of the Files app through a button. The
/// access to a picked folder ends with the application; a bookmark gives it back at the next start.
/// </summary>
partial class LibreWpfFileDialogs
{
	/// <summary>The bookmarks by the paths of their folders.</summary>
	static readonly string bookmarkFile = Path.Combine(IdeFiles.Data, "Library", "bookmarks.plist");

	/// <summary>Shows the system's picker for a folder.</summary>
	internal static string? PickFolder()
	{
		if (Show(new PortableFileDialogRequest("PickFolder", null, null, null, null, null, null, 0)) is not { SelectedPaths: [var folder, ..] })
			return null;
		if (s_access.TryGetValue(folder, out NSUrl? url)) {
			var bookmarks = ReadBookmarks();
			AddBookmark(bookmarks, url);
			WriteBookmarks(bookmarks);
		}
		return folder;
	}

	/// <summary>Whether the path is in a folder that the user has picked, now or in an earlier run.</summary>
	internal static bool IsPicked(string path) => s_access.Keys.Any(folder => (path.TrimEnd('/') + "/").StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal));

	/// <summary>Opens the picked folders of earlier runs again.</summary>
	/// <returns>The old and the new paths of those that were moved.</returns>
	internal static (string Old, string New)[] OpenPicked()
	{
		var moved = new List<(string, string)>();
		var bookmarks = ReadBookmarks();
		foreach (NSString key in bookmarks.Keys.Cast<NSString>().ToArray()) {
			var url = NSUrl.FromBookmarkData((NSData)bookmarks[key]!, NSUrlBookmarkResolutionOptions.WithoutUI, null, out bool isStale, out NSError? error);
			if (url?.Path == null || error != null) {
				// It may be on a disk that is connected again later.
				Console.Error.WriteLine("[launcher] a folder of the Files app cannot be opened: " + error?.LocalizedDescription);
				continue;
			}
			Access(url);
			string before = key.ToString();
			if (url.Path == before && !isStale)
				continue;
			if (url.Path != before) {
				moved.Add((before, url.Path));
				bookmarks.Remove(key);
			}
			AddBookmark(bookmarks, url);
			WriteBookmarks(bookmarks);
		}
		return [.. moved];
	}

	static NSMutableDictionary ReadBookmarks() => NSMutableDictionary.FromFile(bookmarkFile) ?? new NSMutableDictionary();

	static void WriteBookmarks(NSMutableDictionary bookmarks)
	{
		if (!bookmarks.WriteToUrl(NSUrl.FromFilename(bookmarkFile), out NSError? error))
			Console.Error.WriteLine("[launcher] the folders of the Files app will not be open in the next run: " + error?.LocalizedDescription);
	}

	static void AddBookmark(NSMutableDictionary bookmarks, NSUrl url)
	{
		if (url.CreateBookmarkData(NSUrlBookmarkCreationOptions.MinimalBookmark, [], null, out NSError? error) is { } bookmark && error == null)
			bookmarks[new NSString(url.Path!)] = bookmark;
		else
			Console.Error.WriteLine("[launcher] a folder of the Files app will not be open in the next run: " + error?.LocalizedDescription);
	}
}
