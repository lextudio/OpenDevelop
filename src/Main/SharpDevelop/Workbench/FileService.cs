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
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AvalonEdit.Utils;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using Microsoft.VisualStudio.Threading;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.AvalonEdit.Document;

namespace ICSharpCode.SharpDevelop.Workbench
{
	sealed class FileService : IFileService
	{
		public FileService()
		{
			SD.ParserService.LoadSolutionProjectsThread.Finished += ParserServiceLoadSolutionProjectsThreadEnded;
		}
		
		void ParserServiceLoadSolutionProjectsThreadEnded(object sender, EventArgs e)
		{
			var displayBindingService = SD.DisplayBindingService;
			foreach (IViewContent content in SD.Workbench.ViewContentCollection.ToArray()) {
				displayBindingService.AttachSubWindows(content, true);
			}
		}
		
		#region Options
		/// <summary>used for OptionBinding</summary>
		public static FileService Instance {
			get { return (FileService)SD.FileService; }
		}
		
		IRecentOpen recentOpen;
		
		public IRecentOpen RecentOpen {
			get {
				return LazyInitializer.EnsureInitialized(
					ref recentOpen, () => new RecentOpen(SD.PropertyService.NestedProperties("RecentOpen")));
			}
		}
		
		public bool DeleteToRecycleBin {
			get {
				return RecycleBin.Choice == true;
			}
			set {
				// The options page stores its boxes unchanged too, which is no answer of a user who was not asked yet.
				if (value != DeleteToRecycleBin)
					RecycleBin.Choice = value;
			}
		}
		
		public bool SaveUsingTemporaryFile {
			get {
				return SD.PropertyService.Get("SharpDevelop.SaveUsingTemporaryFile", true);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.SaveUsingTemporaryFile", value);
			}
		}
		#endregion
		
		#region DefaultFileEncoding
		public int DefaultFileEncodingCodePage {
			get { return SD.PropertyService.Get("SharpDevelop.DefaultFileEncoding", 65001); }
			set { SD.PropertyService.Set("SharpDevelop.DefaultFileEncoding", value); }
		}
		
		public Encoding DefaultFileEncoding {
			get {
				return Encoding.GetEncoding(DefaultFileEncodingCodePage);
			}
		}
		
		readonly EncodingInfo[] allEncodings = Encoding.GetEncodings().OrderBy(e => e.DisplayName).ToArray();
		
		public IReadOnlyList<EncodingInfo> AllEncodings {
			get { return allEncodings; }
		}
		
		public EncodingInfo DefaultFileEncodingInfo {
			get {
				int cp = DefaultFileEncodingCodePage;
				return allEncodings.Single(e => e.CodePage == cp);
			}
			set {
				DefaultFileEncodingCodePage = value.CodePage;
			}
		}
		#endregion
		
		#region GetFileContent
		public ITextSource GetFileContent(FileName fileName)
		{
			return GetFileContentForOpenFile(fileName) ?? GetFileContentFromDisk(fileName, CancellationToken.None);
		}
		
		public ITextSource GetFileContent(string fileName)
		{
			return GetFileContent(FileName.Create(fileName));
		}
		
		public ITextSource GetFileContentForOpenFile(FileName fileName)
		{
			return SD.MainThread.InvokeIfRequired(
				delegate {
					OpenedFile file = this.GetOpenedFile(fileName);
					if (file != null) {
						if (file.CurrentView != null) {
							IFileDocumentProvider provider = file.CurrentView.GetService<IFileDocumentProvider>();
							if (provider != null) {
								IDocument document = provider.GetDocumentForFile(file);
								if (document != null) {
									return document.CreateSnapshot();
								}
							}
						}
						
						using (Stream s = file.OpenRead()) {
							// load file
							return new StringTextSource(FileReader.ReadFileContent(s, DefaultFileEncoding));
						}
					}
					return null;
				});
		}
		
		public ITextSource GetFileContentFromDisk(FileName fileName, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string text = FileReader.ReadFileContent(fileName, DefaultFileEncoding);
			DateTime lastWriteTime = File.GetLastWriteTimeUtc(fileName);
			return new StringTextSource(text, new OnDiskTextSourceVersion(lastWriteTime));
		}

		public async Task<ITextSource> GetFileContentAsync(FileName fileName, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var factory = SD.JoinableTaskFactory;
			ITextSource open = await factory.RunAsync(async () => {
				await factory.SwitchToMainThreadAsync(cancellationToken);
				return GetFileContentForOpenFile(fileName);
			});
			// The disk read must not hold the main thread.
			await TaskScheduler.Default;
			return open ?? await GetFileContentFromDiskAsync(fileName, cancellationToken).ConfigureAwait(false);
		}

		public async Task<ITextSource> GetFileContentFromDiskAsync(FileName fileName, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			byte[] bytes = await File.ReadAllBytesAsync(fileName, cancellationToken).ConfigureAwait(false);
			DateTime lastWriteTime = File.GetLastWriteTimeUtc(fileName);
			string text;
			using (var stream = new MemoryStream(bytes, false)) {
				text = FileReader.ReadFileContent(stream, DefaultFileEncoding);
			}
			return new StringTextSource(text, new OnDiskTextSourceVersion(lastWriteTime));
		}
		#endregion
		
		#region BrowseForFolder
		public string BrowseForFolder(string description, string selectedPath)
		{
			if (TestMode.IsActive) {
				string folder = TestDialogAnswers.TryDequeue(TestDialogAnswers.Folder, out var queued) && queued.Length > 0 ? queued[0] : null;
				LoggingService.Info("OD_TEST_MODE: suppressed folder dialog \"" + StringParser.Parse(description) + "\", auto-answered " + (folder ?? "null (cancel)"));
				return folder;
			}
			// WinForms FolderBrowserDialog replaced with WPF's Microsoft.Win32.OpenFolderDialog.
			var dialog = new Microsoft.Win32.OpenFolderDialog {
				Title = StringParser.Parse(description)
			};
			if (selectedPath != null && selectedPath.Length > 0 && Directory.Exists(selectedPath)) {
				dialog.InitialDirectory = selectedPath;
			}
			if (dialog.ShowDialog() == true) {
				return dialog.FolderName;
			} else {
				return null;
			}
		}
		#endregion
		
		#region OpenedFile
		Dictionary<FileName, OpenedFile> openedFileDict = new Dictionary<FileName, OpenedFile>();
		readonly HashSet<OpenedFile> publishedDocuments = new HashSet<OpenedFile>();
		long documentLifecycleRevision;
		
		/// <inheritdoc/>
		public IReadOnlyList<OpenedFile> OpenedFiles {
			get {
				SD.MainThread.VerifyAccess();
				return openedFileDict.Values.ToArray();
			}
		}
		
		/// <inheritdoc/>
		public OpenedFile GetOpenedFile(string fileName)
		{
			return GetOpenedFile(FileName.Create(fileName));
		}
		
		/// <inheritdoc/>
		public OpenedFile GetOpenedFile(FileName fileName)
		{
			if (fileName == null)
				throw new ArgumentNullException("fileName");
			
			SD.MainThread.VerifyAccess();
			
			OpenedFile file;
			openedFileDict.TryGetValue(fileName, out file);
			return file;
		}
		
		/// <inheritdoc/>
		public OpenedFile GetOrCreateOpenedFile(string fileName)
		{
			return GetOrCreateOpenedFile(FileName.Create(fileName));
		}
		
		/// <inheritdoc/>
		public OpenedFile GetOrCreateOpenedFile(FileName fileName)
		{
			if (fileName == null)
				throw new ArgumentNullException("fileName");
			
			OpenedFile file;
			if (!openedFileDict.TryGetValue(fileName, out file)) {
				openedFileDict[fileName] = file = new FileServiceOpenedFile(this, fileName);
			}
			return file;
		}
		
		/// <inheritdoc/>
		public OpenedFile CreateUntitledOpenedFile(string defaultName, byte[] content)
		{
			if (defaultName == null)
				throw new ArgumentNullException("defaultName");
			
			OpenedFile file = new FileServiceOpenedFile(this, content);
			file.FileName = new FileName(file.GetHashCode() + "/" + defaultName);
			openedFileDict[file.FileName] = file;
			return file;
		}
		
		/// <summary>Called by OpenedFile.set_FileName to update the dictionary.</summary>
		internal void OpenedFileFileNameChange(OpenedFile file, FileName oldName, FileName newName)
		{
			if (oldName == null) return; // File just created with NewFile where name is being initialized.
			
			LoggingService.Debug("OpenedFileFileNameChange: " + oldName + " => " + newName);
			
			if (openedFileDict[oldName] != file)
				throw new ArgumentException("file must be registered as oldName");
			// Under a name that differs in case only it finds itself.
			if (openedFileDict.TryGetValue(newName, out OpenedFile oldFile) && oldFile != file) {
				if (oldFile.CurrentView != null) {
					if (oldFile.CurrentView.WorkbenchWindow != null)
						oldFile.CurrentView.WorkbenchWindow.CloseWindow(true);
				} else {
					throw new ArgumentException("there already is a file with the newName");
				}
			}
			openedFileDict.Remove(oldName);
			openedFileDict[newName] = file;
			if (publishedDocuments.Contains(file))
				MessageBus.Send(this, new DocumentRenamedMessageEventArgs(file, oldName, newName, NextDocumentLifecycleRevision()));
		}
		
		/// <summary>Called by OpenedFile.UnregisterView to update the dictionary.</summary>
		internal void OpenedFileClosed(OpenedFile file)
		{
			OpenedFile existing;
			if (openedFileDict.TryGetValue(file.FileName, out existing) && existing != file)
				throw new ArgumentException("file must be registered");
			
			openedFileDict.Remove(file.FileName);
			LoggingService.Debug("OpenedFileClosed: " + file.FileName);
			if (publishedDocuments.Remove(file))
				MessageBus.Send(this, new DocumentClosedMessageEventArgs(file, file.FileName, NextDocumentLifecycleRevision()));
		}

		/// <summary>Called after the registered view set of an open document changes.</summary>
		internal void OpenedFileViewsChanged(OpenedFile file)
		{
			if (!publishedDocuments.Contains(file))
				return;

			MessageBus.Send(this, new DocumentViewsChangedMessageEventArgs(
				file,
				file.RegisteredViewContents.ToArray(),
				NextDocumentLifecycleRevision()));
		}

		void PublishDocumentOpened(OpenedFile file, IViewContent initialView)
		{
			if (publishedDocuments.Add(file))
				MessageBus.Send(this, new DocumentOpenedMessageEventArgs(file, initialView, NextDocumentLifecycleRevision()));
		}

		long NextDocumentLifecycleRevision() => ++documentLifecycleRevision;
		#endregion
		
		#region CheckFileName
		/// <inheritdoc/>
		public bool CheckFileName(string path)
		{
			if (FileUtility.IsValidPath(path))
				return true;
			SD.MessageService.ShowMessage(StringParser.Parse("${res:ICSharpCode.SharpDevelop.Commands.SaveFile.InvalidFileNameError}", new StringTagPair("FileName", path)));
			return false;
		}
		
		/// <inheritdoc/>
		public bool CheckDirectoryEntryName(string name)
		{
			if (FileUtility.IsValidDirectoryEntryName(name))
				return true;
			SD.MessageService.ShowMessage(StringParser.Parse("${res:ICSharpCode.SharpDevelop.Commands.SaveFile.InvalidFileNameError}", new StringTagPair("FileName", name)));
			return false;
		}
		#endregion
		
		#region OpenFile (ViewContent)
		/// <inheritdoc/>
		public bool IsOpen(FileName fileName)
		{
			return GetOpenFile(fileName) != null;
		}
		
		/// <inheritdoc/>
		public IViewContent OpenFile(FileName fileName)
		{
			return OpenFile(fileName, true);
		}
		
		/// <inheritdoc/>
		public IViewContent OpenFile(FileName fileName, bool switchToOpenedView)
		{
			if (fileName == null)
				throw new ArgumentNullException("fileName");
			LoggingService.Info("Open file " + fileName);
			
			IViewContent viewContent = GetOpenFile(fileName);
			if (viewContent != null) {
				if (switchToOpenedView) {
					viewContent.WorkbenchWindow.SelectWindow();
				}
				return viewContent;
			}
			
			IDisplayBinding binding = SD.DisplayBindingService.GetBindingPerFileName(fileName);
			
			if (binding == null && FileUtility.IsUrl(fileName) && Uri.TryCreate(fileName, UriKind.Absolute, out var address)
			    && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)) {
				// No view of the IDE shows web pages: the browser does.
				ShellOpener.OpenOrTell(opener => opener.OpenLink(address.AbsoluteUri));
				return null;
			}
			if (binding == null) {
				binding = new ErrorFallbackBinding("Could not find any display binding for " + Path.GetFileName(fileName));
			}
			if (FileUtility.ObservedLoad(new NamedFileOperationDelegate(new LoadFileWrapper(this, binding, switchToOpenedView).Invoke), fileName) == FileOperationResult.OK) {
				RecentOpen.AddRecentFile(fileName);
			}
			return GetOpenFile(fileName);
		}
		
		/// <inheritdoc/>
		public IViewContent OpenFileWith(FileName fileName, IDisplayBinding displayBinding, bool switchToOpenedView)
		{
			if (displayBinding == null)
				throw new ArgumentNullException("displayBinding");
			if (FileUtility.ObservedLoad(new NamedFileOperationDelegate(new LoadFileWrapper(this, displayBinding, switchToOpenedView).Invoke), fileName) == FileOperationResult.OK) {
				RecentOpen.AddRecentFile(fileName);
			}
			return GetOpenFile(fileName);
		}
		
		sealed class LoadFileWrapper
		{
			readonly FileService fileService;
			readonly IDisplayBinding binding;
			readonly bool switchToOpenedView;
			
			public LoadFileWrapper(FileService fileService, IDisplayBinding binding, bool switchToOpenedView)
			{
				this.fileService = fileService;
				this.binding = binding;
				this.switchToOpenedView = switchToOpenedView;
			}
			
			public void Invoke(FileName fileName)
			{
				OpenedFile file = fileService.GetOrCreateOpenedFile(fileName);
				try {
					IViewContent newContent = binding.CreateContentForFile(file);
					if (newContent != null) {
						CheckCanRead(file, newContent);
						SD.DisplayBindingService.AttachSubWindows(newContent, false);
						SD.Workbench.ShowView(newContent, switchToOpenedView);
						fileService.PublishDocumentOpened(file, newContent);
					}
				} finally {
					file.CloseIfAllViewsClosed();
				}
			}
		}
		
		/// <summary>
		/// A view reads its file when its tab becomes active, which may be after the call that opened it. A file that another program
		/// holds is found here, where the caller tells the user, and no tab is opened for it.
		/// </summary>
		static void CheckCanRead(OpenedFile file, IViewContent newContent)
		{
			if (file.CurrentView != null || !file.RegisteredViewContents.Contains(newContent) || !File.Exists(file.FileName))
				return;
			try {
				file.OpenRead().Dispose();
			} catch {
				newContent.Dispose();
				throw;
			}
		}

		/// <inheritdoc/>
		public IViewContent NewFile(string defaultName, string content)
		{
			return NewFile(defaultName, DefaultFileEncoding.GetBytesWithPreamble(content));
		}
		
		/// <inheritdoc/>
		public IViewContent NewFile(string defaultName, byte[] content)
		{
			if (defaultName == null)
				throw new ArgumentNullException("defaultName");
			if (content == null)
				throw new ArgumentNullException("content");
			
			var displayBindingService = SD.DisplayBindingService;
			IDisplayBinding binding = displayBindingService.GetBindingPerFileName(FileName.Create(defaultName));
			
			if (binding == null) {
				binding = new ErrorFallbackBinding("Can't create display binding for file " + defaultName);
			}
			OpenedFile file = CreateUntitledOpenedFile(defaultName, content);
			
			IViewContent newContent = binding.CreateContentForFile(file);
			if (newContent == null) {
				LoggingService.Warn("Created view content was null - DefaultName:" + defaultName);
				file.CloseIfAllViewsClosed();
				return null;
			}
			
			displayBindingService.AttachSubWindows(newContent, false);
			
			SD.Workbench.ShowView(newContent);
			PublishDocumentOpened(file, newContent);
			return newContent;
		}
		
		/// <inheritdoc/>
		public IReadOnlyList<FileName> OpenPrimaryFiles {
			get {
				List<FileName> fileNames = new List<FileName>();
				foreach (IViewContent content in SD.Workbench.ViewContentCollection) {
					FileName contentName = content.PrimaryFileName;
					if (contentName != null && !fileNames.Contains(contentName))
						fileNames.Add(contentName);
				}
				return fileNames;
			}
		}
		
		/// <inheritdoc/>
		public IViewContent GetOpenFile(FileName fileName)
		{
			if (fileName != null) {
				foreach (IViewContent content in SD.Workbench.ViewContentCollection) {
					string contentName = content.PrimaryFileName;
					if (contentName != null) {
						if (FileUtility.IsEqualFileName(fileName, contentName))
							return content;
					}
				}
			}
			return null;
		}
		
		sealed class ErrorFallbackBinding : IDisplayBinding
		{
			string errorMessage;
			
			public ErrorFallbackBinding(string errorMessage)
			{
				this.errorMessage = errorMessage;
			}
			
			public bool CanCreateContentForFile(FileName fileName)
			{
				return true;
			}
			
			public IViewContent CreateContentForFile(OpenedFile file)
			{
				return new SimpleViewContent(errorMessage) { TitleName = Path.GetFileName(file.FileName) };
			}
			
			public bool IsPreferredBindingForFile(FileName fileName)
			{
				return false;
			}
			
			public double AutoDetectFileContent(FileName fileName, Stream fileContent, string detectedMimeType)
			{
				return double.NegativeInfinity;
			}
		}
		
		/// <inheritdoc/>
		public IViewContent JumpToFilePosition(FileName fileName, int line, int column)
		{
			LoggingService.InfoFormatted("FileService\n\tJumping to File Position:  [{0} : {1}x{2}]", fileName, line, column);
			
			if (fileName == null) {
				return null;
			}
			
			NavigationService.SuspendLogging();
			bool loggingResumed = false;
			
			try {
				IViewContent content = OpenFile(fileName);
				IPositionable positionable = content != null ? content.GetService<IPositionable>() : null;
				if (positionable != null) {
					content.WorkbenchWindow.ActiveViewContent = content;
					NavigationService.ResumeLogging();
					loggingResumed = true;
					positionable.JumpTo(Math.Max(1, line), Math.Max(1, column));
				} else {
					NavigationService.ResumeLogging();
					loggingResumed = true;
					NavigationService.Log(content);
				}
				
				return content;
				
			} finally {
				LoggingService.InfoFormatted("FileService\n\tJumped to File Position:  [{0} : {1}x{2}]", fileName, line, column);
				
				if (!loggingResumed) {
					NavigationService.ResumeLogging();
				}
			}
		}
		
		/// <inheritdoc/>
		public IViewContent OpenFileInPreview(FileName fileName)
		{
			bool wasOpen = fileName != null && GetOpenFile(fileName) != null;
			return MarkAsPreview(OpenFile(fileName), wasOpen);
		}

		/// <inheritdoc/>
		public IViewContent PreviewFilePosition(FileName fileName, int line, int column)
		{
			bool wasOpen = fileName != null && GetOpenFile(fileName) != null;
			return MarkAsPreview(JumpToFilePosition(fileName, line, column), wasOpen);
		}

		// Only a file this call opened becomes the preview: one the user already has open keeps its tab.
		static IViewContent MarkAsPreview(IViewContent content, bool wasOpen)
		{
			if (!wasOpen && content?.WorkbenchWindow != null && DocumentTabOptions.PreviewNavigatedFiles)
				content.WorkbenchWindow.IsPreview = true;
			return content;
		}

		public IEnumerable<IViewContent> ShowOpenWithDialog(IEnumerable<FileName> fileNames, bool switchToOpenedView = true)
		{
			var fileNamesList = fileNames.ToList();
			if (fileNamesList.Count == 0)
				return Enumerable.Empty<IViewContent>();
			
			var displayBindingService = SD.DisplayBindingService;
			List<DisplayBindingDescriptor> codons = displayBindingService.GetCodonsPerFileName(fileNamesList[0]).ToList();
			for (int i = 1; i < fileNamesList.Count; i++) {
				var codonsForThisFile = displayBindingService.GetCodonsPerFileName(fileNamesList[i]);
				codons.RemoveAll(c => !codonsForThisFile.Contains(c));
			}
			if (codons.Count == 0)
				return Enumerable.Empty<IViewContent>();
			
			int defaultCodonIndex = codons.IndexOf(displayBindingService.GetDefaultCodonPerFileName(fileNamesList[0]));
			if (defaultCodonIndex < 0)
				defaultCodonIndex = 0;
			var dialog = new OpenWithDialog(codons, defaultCodonIndex, Path.GetExtension(fileNamesList[0])) {
				Owner = SD.Workbench.MainWindow
			};
			var result = new List<IViewContent>();
			if (dialog.ShowDialog() != true)
				return result;
			var chosenBinding = dialog.SelectedBinding;
			foreach (var fileName in fileNamesList) {
				IViewContent vc = OpenFileWith(fileName, chosenBinding.Binding, switchToOpenedView);
				if (vc != null)
					result.Add(vc);
			}
			return result;
		}
		#endregion
		
		#region Remove/Rename/Copy
		/// <summary>
		/// Removes a file, raising the appropriate events. This method may show message boxes.
		/// </summary>
		public void RemoveFile(string fileName, bool isDirectory)
		{
			FileCancelEventArgs eargs = new FileCancelEventArgs(fileName, isDirectory);
			OnFileRemoving(eargs);
			if (eargs.Cancel)
				return;
			if (!eargs.OperationAlreadyDone) {
				if (isDirectory) {
					try {
						if (Directory.Exists(fileName)) {
							RecycleBin.Delete(fileName, isDirectory: true);
						}
					} catch (Exception e) {
						SD.MessageService.ShowHandledException(e, StringParser.Format("${res:ProjectBrowser.Delete.Failed}", fileName));
					}
				} else {
					try {
						if (File.Exists(fileName)) {
							RecycleBin.Delete(fileName, isDirectory: false);
						}
					} catch (Exception e) {
						SD.MessageService.ShowHandledException(e, StringParser.Format("${res:ProjectBrowser.Delete.Failed}", fileName));
					}
				}
			}
			OnFileRemoved(new FileEventArgs(fileName, isDirectory));
		}
		
		/// <summary>
		/// Renames or moves a file, raising the appropriate events. This method may show message boxes.
		/// </summary>
		public bool RenameFile(string oldName, string newName, bool isDirectory)
		{
			if (string.Equals(FileUtility.NormalizePath(oldName),
				    FileUtility.NormalizePath(newName),
				    StringComparison.Ordinal))
				return false;
			FileChangeWatcher.DisableAllChangeWatchers();
			try {
				FileRenamingEventArgs eargs = new FileRenamingEventArgs(oldName, newName, isDirectory);
				OnFileRenaming(eargs);
				if (eargs.Cancel)
					return false;
				if (!eargs.OperationAlreadyDone) {
					try {
						if (isDirectory) {
							Directory.Move(oldName, newName);
						} else {
							File.Move(oldName, newName);
						}
					} catch (Exception e) {
						SD.MessageService.ShowHandledException(e, StringParser.Format("${res:ProjectBrowser.Rename.Failed}", oldName));
						return false;
					}
				}
				OnFileRenamed(new FileRenameEventArgs(oldName, newName, isDirectory));
				return true;
			} finally {
				FileChangeWatcher.EnableAllChangeWatchers();
			}
		}
		
		/// <summary>
		/// Copies a file, raising the appropriate events. This method may show message boxes.
		/// </summary>
		public bool CopyFile(string oldName, string newName, bool isDirectory, bool overwrite)
		{
			if (FileUtility.IsEqualFileName(oldName, newName))
				return false;
			FileRenamingEventArgs eargs = new FileRenamingEventArgs(oldName, newName, isDirectory);
			OnFileCopying(eargs);
			if (eargs.Cancel)
				return false;
			if (!eargs.OperationAlreadyDone) {
				try {
					if (FileHelpers.CheckRenameOrReplacePossible(eargs, overwrite)) {
						if (isDirectory) {
							FileUtility.DeepCopy(oldName, newName, overwrite);
						} else {
							File.Copy(oldName, newName, overwrite);
						}
					}
				} catch (Exception e) {
					SD.MessageService.ShowHandledException(e, StringParser.Format("${res:ProjectBrowser.Copy.Failed}", oldName));
					return false;
				}
			}
			OnFileCopied(new FileRenameEventArgs(oldName, newName, isDirectory));
			return true;
		}
		
		void OnFileRemoved(FileEventArgs e)
		{
			if (FileRemoved != null) {
				FileRemoved(this, e);
			}
		}
		
		void OnFileRemoving(FileCancelEventArgs e)
		{
			if (FileRemoving != null) {
				FileRemoving(this, e);
			}
		}
		
		void OnFileRenamed(FileRenameEventArgs e)
		{
			if (FileRenamed != null) {
				FileRenamed(this, e);
			}
		}
		
		void OnFileRenaming(FileRenamingEventArgs e)
		{
			if (FileRenaming != null) {
				FileRenaming(this, e);
			}
		}
		
		void OnFileCopied(FileRenameEventArgs e)
		{
			if (FileCopied != null) {
				FileCopied(this, e);
			}
		}
		
		void OnFileCopying(FileRenamingEventArgs e)
		{
			if (FileCopying != null) {
				FileCopying(this, e);
			}
		}
		
		public event EventHandler<FileRenamingEventArgs> FileRenaming;
		public event EventHandler<FileRenameEventArgs> FileRenamed;
		
		public event EventHandler<FileRenamingEventArgs> FileCopying;
		public event EventHandler<FileRenameEventArgs> FileCopied;
		
		public event EventHandler<FileCancelEventArgs> FileRemoving;
		public event EventHandler<FileEventArgs> FileRemoved;
		#endregion
		
		#region FileCreated/Replaced
		/// <summary>
		/// Fires the event handlers for a file being created.
		/// </summary>
		/// <param name="fileName">The name of the file being created. This should be a fully qualified path.</param>
		/// <param name="isDirectory">Set to true if this is a directory</param>
		/// <returns>True if the operation can proceed, false if an event handler cancelled the operation.</returns>
		public bool FireFileReplacing(string fileName, bool isDirectory)
		{
			FileCancelEventArgs e = new FileCancelEventArgs(fileName, isDirectory);
			if (FileReplacing != null) {
				FileReplacing(this, e);
			}
			return !e.Cancel;
		}
		
		/// <summary>
		/// Fires the event handlers for a file being replaced.
		/// </summary>
		/// <param name="fileName">The name of the file being created. This should be a fully qualified path.</param>
		/// <param name="isDirectory">Set to true if this is a directory</param>
		public void FireFileReplaced(string fileName, bool isDirectory)
		{
			if (FileReplaced != null) {
				FileReplaced(this, new FileEventArgs(fileName, isDirectory));
			}
		}
		
		/// <summary>
		/// Fires the event handlers for a file being created.
		/// </summary>
		/// <param name="fileName">The name of the file being created. This should be a fully qualified path.</param>
		/// <param name="isDirectory">Set to true if this is a directory</param>
		public void FireFileCreated(string fileName, bool isDirectory)
		{
			if (FileCreated != null) {
				FileCreated(this, new FileEventArgs(fileName, isDirectory));
			}
		}
		
		public event EventHandler<FileEventArgs> FileCreated;
		public event EventHandler<FileCancelEventArgs> FileReplacing;
		public event EventHandler<FileEventArgs> FileReplaced;
		#endregion
	}
}
