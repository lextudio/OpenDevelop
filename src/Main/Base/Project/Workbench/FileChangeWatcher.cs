// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	public sealed class FileChangeWatcher : IDisposable
	{
		public static bool DetectExternalChangesOption {
			get {
				return SD.PropertyService.Get("SharpDevelop.FileChangeWatcher.DetectExternalChanges", true);
			}
			set {
				SD.MainThread.VerifyAccess();
				SD.PropertyService.Set("SharpDevelop.FileChangeWatcher.DetectExternalChanges", value);
				foreach (FileChangeWatcher watcher in activeWatchers) {
					watcher.SetWatcher();
				}
			}
		}
		
		public static bool AutoLoadExternalChangesOption {
			get {
				return SD.PropertyService.Get("SharpDevelop.FileChangeWatcher.AutoLoadExternalChanges", true);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.FileChangeWatcher.AutoLoadExternalChanges", value);
			}
		}
		
		static HashSet<FileChangeWatcher> activeWatchers = new HashSet<FileChangeWatcher>();
		
		static int globalDisableCount;
		
		public static bool AllChangeWatchersDisabled {
			get { return globalDisableCount > 0; }
		}
		
		public static void DisableAllChangeWatchers()
		{
			SD.MainThread.VerifyAccess();
			globalDisableCount++;
			foreach (FileChangeWatcher w in activeWatchers)
				w.SetWatcher();
			Project.ProjectChangeWatcher.OnAllChangeWatchersDisabledChanged();
		}
		
		public static void EnableAllChangeWatchers()
		{
			SD.MainThread.VerifyAccess();
			if (globalDisableCount == 0)
				throw new InvalidOperationException();
			globalDisableCount--;
			foreach (FileChangeWatcher w in activeWatchers)
				w.SetWatcher();
			Project.ProjectChangeWatcher.OnAllChangeWatchersDisabledChanged();
		}
		
		/// <summary>
		/// Does what activating the main window does: reloads (or queues for the reload dialog) every
		/// file that changed on disk while the IDE was not the active window. Activation only raises
		/// <c>Activated</c> on a transition, so a window that is already active - or one that never
		/// becomes active, as under OD_TEST_MODE - would otherwise sit on the change forever.
		/// </summary>
		public static void ApplyPendingExternalChanges()
		{
			SD.MainThread.VerifyAccess();
			foreach (FileChangeWatcher w in activeWatchers.ToArray())
				w.MainForm_Activated(null, EventArgs.Empty);
		}
		
		IFileWatcher watcher;
		bool wasChangedExternally = false;
		OpenedFile file;
		
		public FileChangeWatcher(OpenedFile file)
		{
			if (file == null)
				throw new ArgumentNullException("file");
			this.file = file;
			SD.Workbench.MainWindow.Activated += MainForm_Activated;
			file.FileNameChanged += file_FileNameChanged;
			activeWatchers.Add(this);
			SetWatcher();
		}

		void file_FileNameChanged(object sender, EventArgs e)
		{
			SetWatcher();
		}
		
		public void Dispose()
		{
			SD.MainThread.VerifyAccess();
			activeWatchers.Remove(this);
			if (file != null) {
				SD.Workbench.MainWindow.Activated -= MainForm_Activated;
				file.FileNameChanged -= file_FileNameChanged;
				file = null;
			}
			if (watcher != null) {
				watcher.Dispose();
				watcher = null;
			}
		}
		
		bool enabled = true;
		
		public bool Enabled {
			get { return enabled; }
			set {
				enabled = value;
				SetWatcher();
			}
		}
		
		void SetWatcher()
		{
			SD.MainThread.VerifyAccess();
			
			if (watcher != null) {
				watcher.EnableRaisingEvents = false;
			}
			
			if (!enabled)
				return;
			if (globalDisableCount > 0)
				return;
			if (!DetectExternalChangesOption)
				return;
			
			string fileName = file.FileName;
			if (string.IsNullOrEmpty(fileName))
				return;
			if (FileUtility.IsUrl(fileName))
				return;
			if (!Path.IsPathRooted(fileName))
				return;
			
			try {
				if (watcher == null) {
					watcher = FileWatchers.Create();
					watcher.SynchronizingObject = SD.MainThread.SynchronizingObject;
					watcher.Changed += OnFileChangedEvent;
					watcher.Created += OnFileChangedEvent;
					watcher.Renamed += OnFileChangedEvent;
					watcher.Error += OnWatcherError;
				}
				watcher.Path = Path.GetDirectoryName(fileName);
				watcher.Filter = Path.GetFileName(fileName);
				watchedWriteTimeUtc = GetWriteTimeUtc(fileName); // first: a change right after the start must differ
				watcher.EnableRaisingEvents = true;
			} catch (PlatformNotSupportedException) {
				if (watcher != null) {
					watcher.Dispose();
				}
				watcher = null;
			} catch (FileNotFoundException) {
				// can occur if directory was deleted externally
				if (watcher != null) {
					watcher.Dispose();
				}
				watcher = null;
			} catch (DirectoryNotFoundException) {
				// can occur if directory was deleted externally
				// (.NET on macOS reports DirectoryNotFoundException for a missing path)
				if (watcher != null) {
					watcher.Dispose();
				}
				watcher = null;
			} catch (ArgumentException) {
				// can occur if parent directory was deleted externally
				if (watcher != null) {
					watcher.Dispose();
				}
				watcher = null;
			}
		}
		
		/// <summary>The file's write time when watching started or a change was last reported. An event that finds the same time
		/// is no news; the error path compares it to tell whether a change was missed.</summary>
		DateTime watchedWriteTimeUtc;

		static DateTime GetWriteTimeUtc(string fileName)
		{
			try {
				return File.Exists(fileName) ? File.GetLastWriteTimeUtc(fileName) : DateTime.MinValue;
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
				return DateTime.MinValue;
			}
		}

		/// <summary>
		/// The watcher may have missed a change (buffer overflow, or it stopped): report one if the write time moved,
		/// then start it again.
		/// </summary>
		void OnWatcherError(object sender, ErrorEventArgs e)
		{
			var failed = (IFileWatcher)sender;
			if (file == null || failed != watcher)
				return;
			string fileName = file.FileName;
			if (GetWriteTimeUtc(fileName) != watchedWriteTimeUtc)
				OnFileChangedEvent(this, new FileSystemEventArgs(WatcherChangeTypes.Changed, Path.GetDirectoryName(fileName), Path.GetFileName(fileName)));
			if (!FileSystemWatcherRecovery.Restart(failed, e, "Open file " + fileName)) {
				failed.Dispose();
				watcher = null;
			}
		}

		void OnFileChangedEvent(object sender, FileSystemEventArgs e)
		{
			if (file == null)
				return;
			// macOS also reports what was written shortly before the watcher started, such as the IDE's own save.
			DateTime writeTimeUtc = GetWriteTimeUtc(file.FileName);
			if (writeTimeUtc == watchedWriteTimeUtc)
				return;
			watchedWriteTimeUtc = writeTimeUtc;
			LoggingService.Debug("File " + file.FileName + " was changed externally: " + e.ChangeType);
			// In the active window nothing else would look: its projects may import the file, as Directory.Build.props.
			Project.ProjectChangeWatcher.RaiseImportsMayHaveChanged();
			if (!wasChangedExternally) {
				wasChangedExternally = true;
				if (SD.Workbench.IsActiveWindow) {
					// delay reloading message a bit, prevents showing two messages
					// when the file changes twice in quick succession; and prevents
					// trying to reload the file while it is still being written
					SD.MainThread.CallLater(
						TimeSpan.FromSeconds(0.5),
						delegate { MainForm_Activated(this, EventArgs.Empty); } );
				}
			}
		}
		
		void MainForm_Activated(object sender, EventArgs e)
		{
			if (wasChangedExternally) {
				wasChangedExternally = false;
				
				if (file == null)
					return;
				
				string fileName = file.FileName;
				if (!File.Exists(fileName))
					return;

				if (AutoLoadExternalChangesOption && !file.IsDirty) {
					if (File.Exists(fileName)) {
						file.ReloadFromDisk();
					}
				} else {
					QueueFileForReloadDialog(file);
					// Nobody else asks when the window is active already or no solution is open. Later, as after an activation:
					// the question about a changed solution comes first, and other files that changed too are in the queue by then.
					SD.MainThread.InvokeAsyncAndForget(Project.ProjectChangeWatcher.AskAboutExternalChanges, System.Windows.Threading.DispatcherPriority.Background);
				}
			}
		}
		
		#region Reload Queue
		static readonly HashSet<OpenedFile> queue = new HashSet<OpenedFile>();
		static volatile bool currentlyReloading;
		
		static void QueueFileForReloadDialog(OpenedFile file)
		{
			if (file == null)
				throw new ArgumentNullException("file");
			lock (queue) {
				queue.Add(file);
			}
		}
		
		static OpenedFile TakeQueuedFile()
		{
			lock (queue) {
				var file = queue.FirstOrDefault();
				if (file != null)
					queue.Remove(file);
				return file;
			}
		}

		public static void AskForReload()
		{
			if (currentlyReloading) return;
			currentlyReloading = true;
			try {
				// One at a time: the queue can grow while a question is on the screen.
				while (TakeQueuedFile() is { } file) {
					string fileName = file.FileName;
					if (!File.Exists(fileName))
						continue;
					string message = StringParser.Parse(
						"${res:ICSharpCode.SharpDevelop.DefaultEditor.Gui.Editor.TextEditorDisplayBinding.FileAlteredMessage}",
						new StringTagPair("File", Path.GetFullPath(fileName))
					);
					if (SD.MessageService.AskQuestion(message, StringParser.Parse("${res:MainWindow.DialogName}"))) {
						if (File.Exists(fileName)) {
							file.ReloadFromDisk();
						}
					} else {
						file.MakeDirty();
					}
				}
			} finally {
				currentlyReloading = false;
			}
		}

		public static void CancelReloadQueue()
		{
			lock (queue) {
				queue.Clear();
			}
		}
		#endregion
	}
}
