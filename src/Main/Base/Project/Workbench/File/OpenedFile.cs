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
using System.Diagnostics;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Represents an opened file.
	/// </summary>
	public abstract class OpenedFile : ICanBeDirty
	{
		protected IViewContent currentView;
		bool inLoadOperation;
		bool inSaveOperation;
		
		/// <summary>
		/// holds unsaved file content in memory when view containing the file was closed but no other view
		/// activated
		/// </summary>
		byte[] fileData;
		
		#region IsDirty
		bool isDirty;
		public event EventHandler IsDirtyChanged;
		
		/// <summary>
		/// Gets/sets if the file is has unsaved changes.
		/// </summary>
		public bool IsDirty {
			get { return isDirty;}
			set {
				if (isDirty != value) {
					isDirty = value;
					
					if (IsDirtyChanged != null) {
						IsDirtyChanged(this, EventArgs.Empty);
					}
				}
			}
		}
		
		/// <summary>
		/// Marks the file as dirty if it currently is not in a load operation.
		/// </summary>
		public virtual void MakeDirty()
		{
			if (!inLoadOperation) {
				this.IsDirty = true;
			}
		}
		#endregion
		
		bool isUntitled;
		
		/// <summary>
		/// Gets if the file is untitled. Untitled files show a "Save as" dialog when they are saved.
		/// </summary>
		public bool IsUntitled {
			get { return isUntitled; }
			protected set { isUntitled = value; }
		}
		
		FileName fileName;
		
		/// <summary>
		/// Gets the name of the file.
		/// </summary>
		public FileName FileName {
			get { return fileName; }
			set {
				// FileName ignores case, but a name that differs in case only is a new one to show.
				if (!string.Equals(fileName, value, StringComparison.Ordinal)) {
					ChangeFileName(value);
				}
			}
		}
		
		protected virtual void ChangeFileName(FileName newValue)
		{
			SD.MainThread.VerifyAccess();
			
			fileName = newValue;
			
			if (FileNameChanged != null) {
				FileNameChanged(this, EventArgs.Empty);
			}
		}
		
		/// <summary>
		/// Occurs when the file name has changed.
		/// </summary>
		public event EventHandler FileNameChanged;
		
		public abstract event EventHandler FileClosed;
		
		/// <summary>
		/// Use this method to save the file to disk using a new name.
		/// </summary>
		public void SaveToDisk(FileName newFileName)
		{
			this.FileName = newFileName;
			this.IsUntitled = false;
			SaveToDisk();
		}
		
		/// <summary>
		/// Writes the current content (with unsaved changes) to <paramref name="copyFileName"/>, keeping this file's
		/// name, untitled state and dirty flag.
		/// </summary>
		public void SaveCopyToDisk(FileName copyFileName)
		{
			if (copyFileName == null)
				throw new ArgumentNullException("copyFileName");
			using (FileStream fs = new FileStream(copyFileName, FileMode.Create, FileAccess.Write)) {
				IViewContent savingView = SelectSavingView();
				if (savingView != null) {
					SaveViewToStream(savingView, fs);
				} else if (fileData != null) {
					fs.Write(fileData, 0, fileData.Length);
				} else {
					using (Stream source = OpenRead())
						source.CopyTo(fs);
				}
			}
		}

		public abstract void RegisterView(IViewContent view);
		public abstract void UnregisterView(IViewContent view);
		
		public virtual void CloseIfAllViewsClosed()
		{
		}
		
		/// <summary>
		/// Forces initialization of the specified view.
		/// </summary>
		public virtual void ForceInitializeView(IViewContent view)
		{
			if (view == null)
				throw new ArgumentNullException("view");
			
			bool success = false;
			try {
				if (currentView != view) {
					if (currentView == null) {
						SwitchedToView(view);
					} else {
						try {
							inLoadOperation = true;
							using (Stream sourceStream = OpenRead()) {
								view.Load(this, sourceStream);
							}
						} finally {
							inLoadOperation = false;
						}
					}
				}
				success = true;
			} finally {
				// Only in case of exceptions:
				// (try-finally with bool is better than try-catch-rethrow because it causes the debugger to stop
				// at the original error location, not at the rethrow)
				if (!success) {
					view.Dispose();
				}
			}
		}
		
		/// <summary>
		/// Gets the list of view contents registered with this opened file.
		/// </summary>
		public abstract IList<IViewContent> RegisteredViewContents {
			get;
		}
		
		/// <summary>
		/// Gets the view content that currently edits this file.
		/// If there are multiple view contents registered, this returns the view content that was last
		/// active. The property might return null even if view contents are registered if the last active
		/// content was closed. In that case, the file is stored in-memory and loaded when one of the
		/// registered view contents becomes active.
		/// </summary>
		public IViewContent CurrentView {
			get { return currentView; }
		}
		
		/// <summary>
		/// Opens the file for reading.
		/// </summary>
		public virtual Stream OpenRead()
		{
			if (fileData != null) {
				return new MemoryStream(fileData, false);
			} else {
				return new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
			}
		}
		
		/// <summary>
		/// Sets the internally stored data to the specified byte array.
		/// This method should only be used when there is no current view or by the
		/// current view.
		/// </summary>
		/// <remarks>
		/// Use this method to specify the initial file content if you use a OpenedFile instance
		/// for a file that doesn't exist on disk but should be automatically created when a view
		/// with the file is saved, e.g. for .resx files created by the forms designer.
		/// </remarks>
		public virtual void SetData(byte[] fileData)
		{
			if (fileData == null)
				throw new ArgumentNullException("fileData");
			if (inLoadOperation)
				throw new InvalidOperationException("SetData cannot be used while loading");
			if (inSaveOperation)
				throw new InvalidOperationException("SetData cannot be used while saving");
			
			this.fileData = fileData;
		}
		
		/// <summary>
		/// Save the file to disk using the current name.
		/// </summary>
		public virtual void SaveToDisk()
		{
			if (IsUntitled)
				throw new InvalidOperationException("Cannot save an untitled file to disk!");
			
			LoggingService.Debug("Save " + FileName);
			bool safeSaving = SD.FileService.SaveUsingTemporaryFile && File.Exists(FileName);
			string saveAs = safeSaving ? FileName + ".bak" : FileName;
			IViewContent savingView = SelectSavingView();
			// No view edits the file and nothing is kept in memory: writing would empty the file.
			if (savingView == null && fileData == null)
				throw new IOException("There is no content to save for " + FileName + ". The file on disk is unchanged.");
			try {
				using (FileStream fs = new FileStream(saveAs, FileMode.Create, FileAccess.Write)) {
				    if (safeSaving && OperatingSystem.IsWindows()) {
						// Copy creation time from source file
						// Because setting the time requires opening the file for write access,
						// we can't use System.IO.File.SetCreationTimeUtc for this, as it would open the file twice,
						// which causes problems when another process is monitoring the directory
						// and reading our new file as soon as we're done writing.
						// Windows-only: NativeMethods.SetFileCreationTime P/Invokes kernel32.dll, which
						// doesn't exist on macOS/Linux - skip there rather than throwing
						// EntryPointNotFoundException on every safe-save (creation time preservation is
						// a Windows Explorer nicety, not required for a correct save).
						NativeMethods.SetFileCreationTime(fs.SafeFileHandle, File.GetCreationTimeUtc(FileName));
					}
					if (savingView != null) {
						SaveViewToStream(savingView, fs);
					} else {
						fs.Write(fileData, 0, fileData.Length);
					}
				}
			} catch when (safeSaving) {
				// The original is untouched, what was written so far is of no use.
				File.Delete(saveAs);
				throw;
			}
			if (safeSaving) {
				// TODO: we should probably use Win32 MoveFileEx to atomically move while replacing the old file
				try {
					File.Delete(FileName);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					// Another program holds the file, which stays as it was.
					if (File.Exists(FileName))
						File.Delete(saveAs);
					throw;
				}
				try {
					File.Move(saveAs, FileName);
				} catch (UnauthorizedAccessException) {
					// sometime File.Move raise exception (TortoiseSVN, Anti-vir ?)
					// try again after short delay
					System.Threading.Thread.Sleep(250);
					File.Move(saveAs, FileName);
				}
			}
			IsDirty = false;
		}
		
//		/// <summary>
//		/// Called before saving the current view. This event is raised both when saving to disk and to memory (for switching between views).
//		/// </summary>
//		public event EventHandler SavingCurrentView;
//
//		/// <summary>
//		/// Called after saving the current view. This event is raised both when saving to disk and to memory (for switching between views).
//		/// </summary>
//		public event EventHandler SavedCurrentView;
		
		
		void SaveCurrentViewToStream(Stream stream)
		{
			SaveViewToStream(currentView, stream);
		}

		void SaveViewToStream(IViewContent view, Stream stream)
		{
//			if (SavingCurrentView != null)
//				SavingCurrentView(this, EventArgs.Empty);
			inSaveOperation = true;
			try {
				view.Save(this, stream);
			} finally {
				inSaveOperation = false;
			}
//			if (SavedCurrentView != null)
//				SavedCurrentView(this, EventArgs.Empty);
		}
		
		/// <summary>
		/// Picks the view whose content gets persisted to disk.
		/// Prefers a view that tracks a LIVE document for this file (IFileDocumentProvider -
		/// e.g. the text editor holding unsaved keystrokes) over the currently active view when
		/// the active view cannot provide one: a secondary visual-designer view attached to the
		/// same .cs file does not own the primary file's editing surface, and asking it to
		/// serialize that file wrote stale disk bytes over the user's dirty buffer (measured
		/// data loss). A view that says it edits the whole file is never passed over. Falls back to currentView, then to the in-memory fileData cache.
		/// </summary>
		IViewContent SelectSavingView()
		{
			if (currentView is null or IWholeFileView || !ShouldPreferLiveCodeDocument())
				return currentView;
			if (TracksLiveDocument(currentView))
				return currentView;
			foreach (IViewContent view in RegisteredViewContents) {
				if (view != currentView && TracksLiveDocument(view))
					return view;
			}
			return currentView;
		}

		bool ShouldPreferLiveCodeDocument()
		{
			string extension = Path.GetExtension(FileName).ToLowerInvariant();
			return extension == ".cs" || extension == ".vb";
		}

		bool TracksLiveDocument(IViewContent view)
		{
			var provider = view == null ? null : view.GetService(typeof(IFileDocumentProvider)) as IFileDocumentProvider;
			return provider != null && provider.GetDocumentForFile(this) != null;
		}

		protected void SaveCurrentView()
		{
			using (MemoryStream memoryStream = new MemoryStream()) {
				SaveCurrentViewToStream(memoryStream);
				fileData = memoryStream.ToArray();
			}
		}
		
		
		public void SwitchedToView(IViewContent newView)
		{
			if (newView == null)
				throw new ArgumentNullException("newView");
			if (currentView == newView)
				return;
			if (currentView != null) {
				if (newView.SupportsSwitchToThisWithoutSaveLoad(this, currentView)
				    || currentView.SupportsSwitchFromThisWithoutSaveLoad(this, newView))
				{
					// switch without Save/Load
					currentView.SwitchFromThisWithoutSaveLoad(this, newView);
					newView.SwitchToThisWithoutSaveLoad(this, currentView);
					
					currentView = newView;
					return;
				}
				SaveCurrentView();
			}
			try {
				inLoadOperation = true;
				Properties memento = GetMemento(newView);
				using (Stream sourceStream = OpenRead()) {
					IViewContent oldView = currentView;
					bool success = false;
					try {
						currentView = newView;
						// don't reset fileData if the file is untitled, because OpenRead() wouldn't be able to read it otherwise
						if (this.IsUntitled == false)
							fileData = null;
						newView.Load(this, sourceStream);
						success = true;
					} finally {
						// Use finally instead of catch+rethrow so that the debugger
						// breaks at the original crash location.
						if (!success) {
							// stay with old view in case of exceptions
							currentView = oldView;
						}
					}
				}
				RestoreMemento(newView, memento);
			} finally {
				inLoadOperation = false;
			}
		}
		
		/// <summary>
		/// Occurs after the file has been read again from the disk. Of the views only the current one has loaded it; a file that is part
		/// of a design may have no current view.
		/// </summary>
		public event EventHandler ReloadedFromDisk;

		public virtual void ReloadFromDisk()
		{
			var r = FileUtility.ObservedLoad(ReloadFromDiskInternal, FileName);
			if (r == FileOperationResult.Failed) {
				if (currentView != null && currentView.WorkbenchWindow != null) {
					currentView.WorkbenchWindow.CloseWindow(true);
				}
			}
		}
		
		void ReloadFromDiskInternal()
		{
			fileData = null;
			if (currentView != null) {
				try {
					inLoadOperation = true;
					Properties memento = GetMemento(currentView);
					using (Stream sourceStream = OpenRead()) {
						currentView.Load(this, sourceStream);
					}
					IsDirty = false;
					RestoreMemento(currentView, memento);
					ReloadSourceOf(currentView);
				} finally {
					inLoadOperation = false;
				}
			} else {
				// Nothing keeps the changes any more.
				IsDirty = false;
			}
			ReloadedFromDisk?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>A design is a secondary view of its source and can stand beside it. The source would load the new text only when it
		/// becomes the active view, and show the old one until then.</summary>
		void ReloadSourceOf(IViewContent design)
		{
			foreach (IViewContent view in RegisteredViewContents.ToArray()) {
				if (view == design || !view.SecondaryViewContents.Contains(design) || !TracksLiveDocument(view))
					continue;
				try {
					using (Stream sourceStream = OpenRead())
						view.Load(this, sourceStream);
				} catch (Exception ex) {
					// The design has the new text, and the source loads it when it is activated.
					LoggingService.Warn("The source beside the design could not load " + FileName, ex);
				}
			}
		}
		
		static Properties GetMemento(IViewContent viewContent)
		{
			IMementoCapable mementoCapable = viewContent.GetService<IMementoCapable>();
			if (mementoCapable == null) {
				return null;
			} else {
				return mementoCapable.CreateMemento();
			}
		}
		
		static void RestoreMemento(IViewContent viewContent, Properties memento)
		{
			if (memento != null) {
				((IMementoCapable)viewContent).SetMemento(memento);
			}
		}
	}
}
