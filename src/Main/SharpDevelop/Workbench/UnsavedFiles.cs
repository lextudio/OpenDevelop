#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Launchers;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Copies of unsaved documents. They are made from time to time, for an IDE that crashes or is killed, and at the end of the
	/// user's session (log out, shut down): the system may end the IDE while it still asks whether to save, GNOME waits 60 seconds,
	/// Windows less. The next start offers the copies. The files themselves are not touched.
	/// </summary>
	static class UnsavedFiles
	{
		/// <summary>One folder with the copies of one run of the IDE. Its lock is held while that run, or the one that offers it, lives.</summary>
		internal sealed class Folder : IDisposable
		{
			readonly FileStream held;
			public string Path { get; }

			Folder(string path, FileStream held)
			{
				Path = path;
				this.held = held;
			}

			static string LockOf(string path) => path + ".lock";

			public static Folder Create(string root)
			{
				CreatePrivateDirectory(root);
				string path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N"));
				var held = new FileStream(LockOf(path), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
				CreatePrivateDirectory(path);
				return new Folder(path, held);
			}

			/// <summary>The folders whose IDE is gone. Of several that start at once, one gets a folder.</summary>
			public static List<Folder> TakeLeft(string root)
			{
				var left = new List<Folder>();
				if (!Directory.Exists(root))
					return left;
				foreach (string path in Directory.GetDirectories(root).OrderBy(Directory.GetLastWriteTimeUtc)) {
					try {
						left.Add(new Folder(path, new FileStream(LockOf(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)));
					} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
						LoggingService.Debug("Unsaved files of another running IDE: " + path);
					}
				}
				return left;
			}

			/// <summary>The text may be private, as the files are that it comes from.</summary>
			static void CreatePrivateDirectory(string path)
			{
				if (OperatingSystem.IsWindows())
					Directory.CreateDirectory(path);
				else
					Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}

			public void Delete()
			{
				if (Directory.Exists(Path))
					Directory.Delete(Path, recursive: true);
				held.Dispose();
				File.Delete(LockOf(Path));
			}

			public void Dispose() => held.Dispose();
		}

		static readonly List<Folder> restored = new();
		static Folder? own;
		static LastSession? copies;
		static DispatcherTimer? timer;

		static string Root => Path.Combine(SD.PropertyService.ConfigDirectory, "unsaved");
		static string UserFolder => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

		/// <param name="close">Closes the main window as the user would, unless it is closing already.</param>
		public static void Watch(Application application, Action close)
		{
			// In a browser and on a tablet the launcher keeps the text itself.
			if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) {
				timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
				timer.Tick += (_, _) => SaveChangesAsync().FireAndForget();
				timer.Start();
			}
			application.SessionEnding += (_, e) => EndSession(application, close, e);
		}

		static void EndSession(Application application, Action close, SessionEndingCancelEventArgs e)
		{
			Save();
			if (!SD.FileService.OpenedFiles.Any(file => file.IsDirty))
				return;
			// WPF would shut the application down now. No question can be shown any more then, and the documents close without one.
			// With this answer the desktop (Windows, or GNOME and others on Linux) shows that the IDE holds up the end of the session.
			// The user can go back to the question here, or end the session anyway, which ends the IDE and leaves the copies.
			e.Cancel = true;
			application.Dispatcher.BeginInvoke(close);
		}

		/// <summary>What was changed since the last time.</summary>
		internal static async Task SaveChangesAsync()
		{
			try {
				if (!Prepare())
					return;
				var (saving, older) = (copies!, restored.ToArray());
				await saving.SaveUnsavedAsync();
				// Meanwhile the IDE may have closed, or another folder was restored.
				if (saving != copies || !saving.HasAllUnsaved)
					return;
				foreach (Folder folder in older)
					if (restored.Remove(folder))
						Try(folder.Delete);
			} catch (Exception e) {
				LoggingService.Warn("The unsaved files could not be copied.", e);
			}
		}

		/// <returns>False when nothing is and was unsaved.</returns>
		static bool Prepare()
		{
			if (own == null && !SD.FileService.OpenedFiles.Any(file => file.IsDirty))
				return false;
			own ??= Folder.Create(Root);
			copies ??= new LastSession(own.Path, UserFolder, SessionPart.Nothing);
			return true;
		}

		/// <summary>Before anything is asked: the answer may never come.</summary>
		static void Save()
		{
			Try(() => {
				if (Prepare() && SaveInPlaceOf(restored, copies!))
					LoggingService.Info("The session ends: unsaved files are copied to " + own!.Path);
			});
		}

		/// <summary>
		/// The new copies hold the restored text too, as it is now. The older ones would be offered beside them, with the same names.
		/// They go only when every new copy is written.
		/// </summary>
		internal static bool SaveInPlaceOf(List<Folder> older, LastSession copies)
		{
			bool saved = copies.SaveUnsaved();
			if (copies.HasAllUnsaved)
				DeleteAll(older);
			return saved;
		}

		static void DeleteAll(List<Folder> folders)
		{
			foreach (Folder folder in folders)
				Try(folder.Delete);
			folders.Clear();
		}

		/// <summary>When the IDE closes and every changed document was saved or given up.</summary>
		public static void Forget()
		{
			timer?.Stop();
			copies?.FinishWriting();
			DeleteAll(restored);
			if (own != null)
				Try(own.Delete);
			own = null;
			copies = null;
		}

		/// <summary>Once the main window is shown and the startup files are open.</summary>
		/// <param name="splashClosed">The start screen is above all windows and would cover the question.</param>
		/// <param name="open">Opens a solution or a folder. It reports what goes wrong itself: the text comes back all the same.</param>
		public static async Task OfferAsync(Task splashClosed, Func<IReadOnlyList<string>, Task> open)
		{
			try {
				foreach (Folder folder in Folder.TakeLeft(Root)) {
					var session = new LastSession(folder.Path, UserFolder, SessionPart.WithUnsavedText);
					session.ForgetSaved();
					string[] names = session.UnsavedDocuments;
					if (names.Length == 0) {
						// Copies without a readable list stay for the user to find.
						if (Directory.GetFiles(folder.Path, "*.copy").Length == 0)
							Try(folder.Delete);
						else
							folder.Dispose();
						continue;
					}
					await splashClosed;
					int answer = await SD.MessageService.ShowCustomDialogAsync("${res:UnsavedFiles.Title}",
						StringParser.Parse("${res:UnsavedFiles.Message}") + "\n\n" + string.Join("\n", names),
						0, 2, "${res:UnsavedFiles.Restore}", "${res:UnsavedFiles.Discard}", "${res:UnsavedFiles.Later}");
					if (answer == 0) {
						// Before its files, which belong to it then. What the user opened meanwhile stays.
						if (SD.ProjectService.CurrentSolution == null && SD.ProjectService.LoadingSolution == null && FolderWorkspace.Root == null)
							await open(session.InitialFiles);
						session.RestoreUnsaved();
						// Kept until the restored text is saved or given up.
						restored.Add(folder);
					} else if (answer == 1) {
						Try(folder.Delete);
					} else {
						session.ForgetAttempt();
						folder.Dispose();
					}
				}
			} catch (Exception e) {
				LoggingService.Warn("Unsaved files of an earlier session could not be offered.", e);
			}
		}

		static void Try(Action action)
		{
			try {
				action();
			} catch (Exception e) {
				LoggingService.Warn("The copies of unsaved files could not be written or removed.", e);
			}
		}
	}
}
