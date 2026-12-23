using System.Diagnostics;
using System.Runtime.InteropServices.JavaScript;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What the page's scripts tell the IDE.</summary>
static partial class PageEvents
{
	/// <param name="hasUnsavedFiles">Asked before the page closes.</param>
	/// <param name="saveSettings">Called now and then and when the page is hidden: a page does not end as a program does.</param>
	[JSImport("globalThis.shell.files.watch")]
	private static partial void WatchPage([JSMarshalAs<JSType.Function<JSType.Boolean>>] Func<bool> hasUnsavedFiles, [JSMarshalAs<JSType.Function<JSType.Boolean>>] Action<bool> saveSettings);

	/// <param name="changed">Gets lines of a <see cref="WatcherChangeTypes"/> as a number, a tab and a path.</param>
	[JSImport("globalThis.shell.folders.watch")]
	private static partial void WatchFolders([JSMarshalAs<JSType.Function<JSType.String>>] Action<string> changed);

	public static void Connect()
	{
		// A failed Debug.Assert of a Debug build would end the page.
		Trace.Listeners.Clear();
		Trace.Listeners.Add(new AssertionLog());
		WatchPage(HasUnsavedFiles, _ => SD.GetService<IShutdownService>()?.SaveState());
		WatchFolders(changes => Application.Current?.Dispatcher.BeginInvoke(() => Report(changes)));
	}

	static bool HasUnsavedFiles()
	{
		try {
			return SD.Workbench?.ViewContentCollection.Any(view => view.IsDirty) == true;
		} catch (Exception e) {
			Console.WriteLine("[files] " + e.Message); // before the workbench is there
			return false;
		}
	}

	static void Report(string changes)
	{
		foreach (string line in changes.Split('\n')) {
			if (line.Split('\t') is [var kind, var file])
				FolderWatchers.Report((WatcherChangeTypes)int.Parse(kind), file);
		}
	}

	sealed class AssertionLog : TraceListener
	{
		public override void Write(string? message) { }
		public override void WriteLine(string? message) { }

		public override void Fail(string? message, string? detailMessage)
			=> Console.WriteLine($"[assertion failed] {message} {detailMessage}\n{new StackTrace(3)}");
	}
}
