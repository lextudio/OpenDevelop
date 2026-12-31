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

using OpenDevelop.Extensibility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;
using OpenDevelop.Extensibility.Shell;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

namespace SearchAndReplace
{
	/// <summary>
	/// Provides all search actions: find next, parallel and sequential find all, mark all, mark result, interactive replace and replace all.
	/// </summary>
	public class SearchManager
	{
		#region FindAll
		/// <summary>
		/// Prepares a parallel search operation.
		/// </summary>
		/// <param name="strategy">The search strategy. Contains the search term and options.</param>
		/// <param name="location">The location to search in.</param>
		/// <param name="progressMonitor">The progress monitor used to report progress.
		/// The parallel search operation will take ownership of this monitor: the monitor is disposed when the search finishes!</param>
		/// <returns>Observable that starts performing the search when subscribed to. Does not support more than one subscriber!</returns>
		public static IObservable<SearchedFile> FindAllParallel(ISearchStrategy strategy, SearchLocation location, IProgressMonitor progressMonitor)
		{
			currentSearchRegion = null;
			SearchableFileContentFinder fileFinder = new SearchableFileContentFinder();
			return new SearchRun(strategy, fileFinder, location.GenerateFileList(), progressMonitor) { Target = location.Target, Selection = location.Selection };
		}
		
		/// <summary>
		/// As <see cref="FindAllParallel"/>, but returns when all matches are known. It may be called on the main thread: the search does not need it.
		/// </summary>
		public static List<SearchedFile> FindAllAndWait(ISearchStrategy strategy, SearchLocation location, IProgressMonitor progressMonitor)
		{
			var found = new List<SearchedFile>();
			using var done = new ManualResetEventSlim(false);
			Exception error = null;
			FindAllParallel(strategy, location, progressMonitor).Subscribe(
				found.Add,
				ex => { error = ex; done.Set(); },
				() => done.Set());
			done.Wait();
			if (error != null)
				throw error;
			return found;
		}

		public static IEnumerable<SearchedFile> FindAll(ISearchStrategy strategy, SearchLocation location, IProgressMonitor progressMonitor)
		{
			currentSearchRegion = null;
			SearchableFileContentFinder fileFinder = new SearchableFileContentFinder();
			return new SearchRun(strategy, fileFinder, location.GenerateFileList(), progressMonitor) { Target = location.Target, Selection = location.Selection }.GetResults();
		}
		
		class SearchableFileContentFinder
		{
			// Snapshots every open file's buffer eagerly, right here in the constructor - which
			// InvokeIfRequired already runs synchronously on whichever thread constructs this
			// finder (the UI thread, for every caller). Reading each buffer *lazily* per file
			// instead (as this used to) needs its own InvokeIfRequired hop back onto the UI thread
			// from inside Create() - fine for FindAll's sequential GetResults(), which runs on the
			// UI thread already, but FindAllParallel's SearchRun.SearchFile calls Create() from a
			// Task.Run background thread: a caller that synchronously blocks the UI thread waiting
			// for that parallel search to finish (rather than pumping the dispatcher while it
			// waits) deadlocks the instant a background thread's hop lands on the wedged UI thread.
			// Doing every hop up front, before any background work starts, removes the possibility
			// entirely regardless of how the caller waits for the search to finish.
			Dictionary<FileName, ITextSource> openFileBuffers = SD.MainThread.InvokeIfRequired(() =>
				SD.FileService.OpenedFiles.ToDictionary(f => f.FileName, f => ReadFile(f.FileName)));

			static ITextSource ReadFile(FileName fileName)
			{
				OpenedFile openedFile = SD.FileService.GetOpenedFile(fileName);
				if (openedFile == null || openedFile.CurrentView == null)
					return null;
				var provider = openedFile.CurrentView.GetService<IFileDocumentProvider>();
				if (provider == null)
					return null;
				IDocument doc = provider.GetDocumentForFile(openedFile);
				if (doc == null)
					return null;
				return doc.CreateSnapshot();
			}

			public ITextSource Create(FileName fileName)
			{
				try {
					if (openFileBuffers.TryGetValue(fileName, out ITextSource buffer) && buffer != null)
						return buffer;
					using (Stream stream = new FileStream(fileName, FileMode.Open, FileAccess.Read)) {
						if (MimeTypeDetection.FindMimeType(stream).StartsWith("text/", StringComparison.Ordinal)) {
							stream.Position = 0;
							return new StringTextSource(ICSharpCode.AvalonEdit.Utils.FileReader.ReadFileContent(stream, SD.FileService.DefaultFileEncoding));
						}
					}
					return null;
				} catch (IOException) {
					return null;
				} catch (UnauthorizedAccessException) {
					return null;
				}
			}
		}
		
		class SearchRun : IObservable<SearchedFile>, IDisposable
		{
			ISearchStrategy strategy;
			SearchableFileContentFinder fileFinder;
			IEnumerable<FileName> fileList;
			IProgressMonitor monitor;
			CancellationTokenSource cts;
			
			public SearchTarget Target { get; set; }
			
			public ISegment Selection { get; set; }
			
			public SearchRun(ISearchStrategy strategy, SearchableFileContentFinder fileFinder, IEnumerable<FileName> fileList, IProgressMonitor monitor)
			{
				this.strategy = strategy;
				this.fileFinder = fileFinder;
				this.fileList = fileList;
				this.monitor = monitor;
				this.cts = new CancellationTokenSource();
			}
			
			public IDisposable Subscribe(IObserver<SearchedFile> observer)
			{
				SearchLog.Log.Debug("Parallel FindAll starting");
				var task = Task.Factory.StartNew(
					delegate {
						var list = fileList.ToList();
						ThrowIfCancellationRequested();
						SearchParallel(list, observer);
					}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
				_ = task.ContinueWith(
					t => {
						SearchLog.Log.Debug("Parallel FindAll finished " + (t.IsFaulted ? "with error" : "successfully"));
						if (t.Exception != null)
							observer.OnError(t.Exception);
						else
							observer.OnCompleted();
						monitor.Dispose();
					}, TaskScheduler.Default);
				return this;
			}
			
			public IEnumerable<SearchedFile> GetResults()
			{
				var list = fileList.ToList();
				foreach (var file in list) {
					ThrowIfCancellationRequested();
					var results = SearchFile(file);
					if (results != null)
						yield return results;
					monitor.Progress += 1.0 / list.Count;
				}
			}
			
			void SearchParallel(List<FileName> files, IObserver<SearchedFile> observer)
			{
				int taskCount = 2 * Environment.ProcessorCount;
				Queue<Task<SearchedFile>> queue = new Queue<Task<SearchedFile>>(taskCount);
				List<Exception> exceptions = new List<Exception>();
				for (int i = 0; i < files.Count; i++) {
					if (i >= taskCount) {
						HandleResult(queue.Dequeue(), observer, exceptions, files);
					}
					if (exceptions.Count > 0) break;
					FileName file = files[i];
					queue.Enqueue(Task.Run(() => SearchFile(file)));
				}
				while (queue.Count > 0) {
					HandleResult(queue.Dequeue(), observer, exceptions, files);
				}
				if (exceptions.Count != 0)
					throw new AggregateException(exceptions);
			}

			void HandleResult(Task<SearchedFile> task, IObserver<SearchedFile> observer, List<Exception> exceptions, List<FileName> files)
			{
				SearchedFile result;
				try {
					result = task.Result;
				} catch (AggregateException ex) {
					exceptions.AddRange(ex.InnerExceptions);
					return;
				}
				if (exceptions.Count == 0 && result != null)
					observer.OnNext(result);
				monitor.Progress += 1.0 / files.Count;
			}
			
			void ThrowIfCancellationRequested()
			{
				monitor.CancellationToken.ThrowIfCancellationRequested();
				cts.Token.ThrowIfCancellationRequested();
			}
			
			public void Dispose()
			{
				// Warning: Dispose() may be called concurrently while the operation is still in progress.
				// We cannot dispose the progress monitor here because it is still in use by the search operation.
				cts.Cancel();
			}
			
			SearchedFile SearchFile(FileName fileName)
			{
				ITextSource source = fileFinder.Create(fileName);
				if (source == null)
					return null;
				
				ThrowIfCancellationRequested();
				ReadOnlyDocument document = null;
				IHighlighter highlighter = null;
				int offset = 0;
				int length = source.TextLength;
				if (Target == SearchTarget.CurrentSelection && Selection != null) {
					offset = Selection.Offset;
					length = Selection.Length;
				}
				List<SearchResultMatch> results = new List<SearchResultMatch>();
				foreach (var result in strategy.FindAll(source, offset, length)) {
					ThrowIfCancellationRequested();
					if (document == null) {
						document = new ReadOnlyDocument(source, fileName);
						highlighter = SD.EditorControlService.CreateHighlighter(document);
						highlighter.BeginHighlighting();
					}
					var start = document.GetLocation(result.Offset);
					var end = document.GetLocation(result.Offset + result.Length);
					var builder = SearchResultFactory.CreateInlineBuilder(start, end, document, highlighter);
					results.Add(new AvalonEditSearchResultMatch(fileName, start, end, result.Offset, result.Length, builder, highlighter.DefaultTextColor, result));
				}
				if (highlighter != null) {
					highlighter.Dispose();
				}
				if (results.Count > 0)
					return new SearchedFile(fileName, results);
				else
					return null;
			}
		}
		#endregion
		
		#region FindNext
		static SearchRegion currentSearchRegion;
		
		/// <summary>Selects the next match, or says that there is none. The status bar says so when the search went on from the beginning.</summary>
		public static SearchResultMatch SelectNext(ISearchStrategy strategy, SearchLocation location)
		{
			var result = FindNext(strategy, location, out bool continued);
			var message = StringParser.Parse("${res:FindInFiles.ContinuedFromBeginning}");
			if (!continued && SD.StatusBar.CurrentMessage == message)
				SD.StatusBar.SetMessage("${res:MainWindow.StatusBar.ReadyMessage}");
			SelectResult(result);
			if (continued)
				SD.StatusBar.SetMessage("${res:FindInFiles.ContinuedFromBeginning}");
			return result;
		}

		static SearchResultMatch FindNext(ISearchStrategy strategy, SearchLocation location, out bool continued)
		{
			continued = false;
			var files = location.GenerateFileList().ToArray();
			if (files.Length == 0)
				return null;
			if (currentSearchRegion == null || !currentSearchRegion.IsSameState(files, strategy, location))
				currentSearchRegion = SearchRegion.CreateSearchRegion(files, strategy, location);
			if (currentSearchRegion == null)
				return null;
			var result = currentSearchRegion.FindNext(out continued);
			if (result == null)
				currentSearchRegion = null;
			return result;
		}
		
		static SearchResultMatch Match(FileName file, IDocument document, ICSharpCode.AvalonEdit.Search.ISearchResult result)
		{
			if (result == null)
				return null;
			return new AvalonEditSearchResultMatch(file, document.GetLocation(result.Offset), document.GetLocation(result.EndOffset),
				result.Offset, result.Length, null, null, result);
		}

		class SearchRegion
		{
			FileName[] files;
			SearchLocation location;
			ISearchStrategy strategy;
			
			/// <param name="continued">The match was found after the search had reached the end and gone on from the beginning.</param>
			public SearchResultMatch FindNext(out bool continued)
			{
				continued = false;
				// Setup search inside current or first file.
				SearchableFileContentFinder finder = new SearchableFileContentFinder();
				int index = GetCurrentFileIndex();
				int startFile = index;
				int selectionStart = 0, selectionLength = 0;
				int i = 0;
				int searchOffset = 0;

				SearchResultMatch result = null;
				
				if (index > -1) {
					ITextEditor editor = GetActiveTextEditor();
					selectionStart = editor.SelectionStart;
					selectionLength = editor.SelectionLength;
					if (editor.SelectionLength > 0)
						searchOffset = editor.SelectionStart + editor.SelectionLength;
					else
						searchOffset = editor.Caret.Offset;
					var document = editor.Document;
					
					int length;
					// if (target == SearchTarget.CurrentSelection) selection will not be null
					// hence use the selection as search region.
					if (location.Selection != null) {
						searchOffset = Math.Max(location.Selection.Offset, searchOffset);
						length = location.Selection.EndOffset - searchOffset;
					} else {
						length = document.TextLength - searchOffset;
					}
					
					// try to find a result
					if (length > 0 && (searchOffset + length) <= document.TextLength)
						result = Match(editor.FileName, document, EditorMatches.Next(strategy, document, searchOffset, searchOffset + length));
				}
				
				// try the other files until we find something, or have processed all of them
				while (result == null && i < files.Length) {
					index = (index + 1) % files.Length;
					
					FileName file = files[index];
					ITextSource buffer = finder.Create(file);
					
					if (buffer == null)
						continue;
					int length;
					if (location.Selection != null) {
						searchOffset = location.Selection.Offset;
						length = location.Selection.Length;
					} else {
						searchOffset = 0;
						length = buffer.TextLength;
					}
					
					// try to find a result
					result = Find(file, new ReadOnlyDocument(buffer, file), searchOffset, length);
					continued = result != null
						&& EditorMatches.ContinuedFromBeginning(startFile, index, location.Selection, selectionStart, selectionLength);
					
					i++;
				}
				
				return result;
			}

			SearchResultMatch Find(FileName file, IDocument document, int searchOffset, int length)
				=> Match(file, document, strategy.FindNext(document, searchOffset, length));
			
			int GetCurrentFileIndex()
			{
				var editor = GetActiveTextEditor();
				if (editor == null)
					return -1;
				return Array.IndexOf(files, editor.FileName);
			}
			
			public static SearchRegion CreateSearchRegion(FileName[] files, ISearchStrategy strategy, SearchLocation location)
			{
				return new SearchRegion(files, strategy, location);
			}
			
			SearchRegion(FileName[] files, ISearchStrategy strategy, SearchLocation location)
			{
				if (files == null)
					throw new ArgumentNullException("files");
				this.files = files;
				this.strategy = strategy;
				this.location = location;
			}
			
			public bool IsSameState(FileName[] files, ISearchStrategy strategy, SearchLocation location)
			{
				return this.files.SequenceEqual(files) &&
					this.strategy.Equals(strategy) &&
					this.location.EqualsWithoutSelection(location);
			}
		}
		#endregion

		#region Mark & Replace(All)
		public static void MarkAll(IObservable<SearchedFile> results)
		{
			int count = 0;
			results.ObserveOnUIThread()
				.Subscribe(
					searchedFile => {
						count++;
						foreach (var m in searchedFile.Matches)
							MarkResult(m, false);
					},
					error => SD.MessageService.ShowException(error),
					() => ShowMarkDoneMessage(count)
				);
		}
		
		/// <param name="inReadOnlyFiles">The matches left as they are, in files that are only there to read, such as decompiled ones.</param>
		public static int ReplaceAll(IEnumerable<SearchedFile> results, string replacement, CancellationToken ct, out int inReadOnlyFiles)
		{
			int count = 0;
			inReadOnlyFiles = 0;
			foreach (var searchedFile in results) {
				ct.ThrowIfCancellationRequested();
				if (IsReadOnly(searchedFile.FileName)) {
					inReadOnlyFiles += searchedFile.Matches.Count;
					continue;
				}
				int difference = 0;
				ITextEditor textArea = OpenTextArea(searchedFile.FileName, false);
				if (textArea != null) {
					using (textArea.Document.OpenUndoGroup()) {
						foreach (var match in searchedFile.Matches) {
							ct.ThrowIfCancellationRequested();
							string newString = match.TransformReplacePattern(replacement);
							textArea.Document.Replace(match.StartOffset + difference, match.Length, newString);
							difference += newString.Length - match.Length;
							count++;
						}
					}
				}
			}
			
			return count;
		}
		
		public static void Replace(SearchResultMatch lastMatch, string replacement)
		{
			if (lastMatch == null || ReadOnlyProjects.RefuseChange(lastMatch.FileName) || IsReadOnly(lastMatch.FileName))
				return;
			ITextEditor textArea = OpenTextArea(lastMatch.FileName);
			if (textArea != null) {
				string text = lastMatch.TransformReplacePattern(replacement);
				textArea.Document.Replace(lastMatch.StartOffset, lastMatch.Length, text);
				// The search goes on behind the new text, which may contain the pattern itself.
				textArea.Select(lastMatch.StartOffset + text.Length, 0);
				textArea.Caret.Offset = lastMatch.StartOffset + text.Length;
			}
		}

		static bool IsReadOnly(FileName fileName)
			=> ReadOnlyProjects.Find(fileName) != null || new FileInfo(fileName) is { Exists: true, IsReadOnly: true };

		static void MarkResult(SearchResultMatch result, bool switchToOpenedView = true)
		{
			ITextEditor textArea = OpenTextArea(result.FileName, switchToOpenedView);
			if (textArea != null) {
				if (switchToOpenedView)
					textArea.Caret.Location = result.StartLocation;

				foreach (var bookmark in SD.BookmarkManager.GetBookmarks(result.FileName)) {
					if (bookmark.CanToggle && bookmark.LineNumber == result.StartLocation.Line) {
						// bookmark or breakpoint already exists at that line
						return;
					}
				}
				SD.BookmarkManager.AddMark(new Bookmark { FileName = result.FileName, Location = result.StartLocation});
			}
		}
		#endregion
		
		#region TextEditor helpers
		static ITextEditor OpenTextArea(string fileName, bool switchToOpenedView = true)
		{
			IViewContent viewContent;
			if (fileName != null) {
				viewContent = SD.FileService.OpenFile(FileName.Create(fileName), switchToOpenedView);
			} else {
				viewContent = SD.Workbench.ActiveViewContent;
			}

			if (viewContent != null) {
				return viewContent.GetService<ITextEditor>();
			}
			return null;
		}
		
		public static ITextEditor GetActiveTextEditor()
		{
			return SD.GetActiveViewContentService<ITextEditor>();
		}
		
		public static ISegment GetActiveSelection(bool useAnchors)
		{
			ITextEditor editor = GetActiveTextEditor();
			if (editor != null) {
				if (useAnchors)
					return new AnchorSegment((TextDocument)editor.Document.GetService(typeof(TextDocument)), editor.SelectionStart, editor.SelectionLength);
				return new TextSegment { StartOffset = editor.SelectionStart, Length = editor.SelectionLength };
			}
			
			return null;
		}
		#endregion
		
		#region Show Messages
		public static void ShowReplaceDoneMessage(int count)
		{
			if (count == 0) {
				ShowNotFoundMessage();
			} else {
				SD.MessageService.ShowMessage(
					StringParser.Parse("${res:ICSharpCode.TextEditor.Document.SearchReplaceManager.ReplaceAllDone}",
					                   new StringTagPair("Count", count.ToString())),
					"${res:Global.FinishedCaptionText}");
			}
		}
		
		static void ShowMarkDoneMessage(int count)
		{
			if (count == 0) {
				ShowNotFoundMessage();
			} else {
				SD.MessageService.ShowMessage(
					StringParser.Parse("${res:ICSharpCode.TextEditor.Document.SearchReplaceManager.MarkAllDone}",
					                   new StringTagPair("Count", count.ToString())),
					"${res:Global.FinishedCaptionText}");
			}
		}

		static void ShowNotFoundMessage()
		{
			SD.MessageService.ShowMessage("${res:Dialog.NewProject.SearchReplace.SearchStringNotFound}", "${res:Dialog.NewProject.SearchReplace.SearchStringNotFound.Title}");
		}
		#endregion

		#region Result display helpers
		public static void SelectResult(SearchResultMatch result)
		{
			if (result == null) {
				ShowNotFoundMessage();
				return;
			}
			var editor = OpenTextArea(result.FileName, true);
			if (editor != null) {
				var start = editor.Document.GetOffset(result.StartLocation.Line, result.StartLocation.Column);
				var end = editor.Document.GetOffset(result.EndLocation.Line, result.EndLocation.Column);
				editor.Caret.Offset = start;
				editor.Select(start, end - start);
			}
		}
		
		/// <summary>The match that is selected in the active editor, also when the user has selected it. Within a selection, that selection is where
		/// to search, so only <paramref name="lastMatch"/>, the one the search has selected, counts there. Null if there is none.</summary>
		public static SearchResultMatch GetSelectedMatch(ISearchStrategy strategy, SearchLocation location, SearchResultMatch lastMatch)
		{
			var editor = GetActiveTextEditor();
			if (editor == null || !IsResultSelected(lastMatch) && (editor.SelectionLength == 0 || location.Target == SearchTarget.CurrentSelection))
				return null;
			var match = EditorMatches.Selected(strategy, editor.Document, editor.SelectionStart, editor.SelectionLength);
			return match != null && location.GenerateFileList().Contains(editor.FileName) ? Match(editor.FileName, editor.Document, match) : null;
		}

		static bool IsResultSelected(SearchResultMatch result)
		{
			if (result == null)
				return false;
			var editor = GetActiveTextEditor();
			if (editor == null)
				return false;
			return result.FileName.Equals(editor.FileName)
				&& result.StartOffset == editor.SelectionStart
				&& result.Length == editor.SelectionLength;
		}
		
		/// <summary>Set at startup: the new API the results are shown through.</summary>
		internal static OpenDevelopExtensibility Extensibility { get; set; }

		/// <summary>
		/// Shows <paramref name="results"/> (for <paramref name="pattern"/>, which titles them) in the Search Results window as they are found, through the new API's
		/// <c>Shell().ShowSearchResultsAsync</c>; the window's stop button stops the search. Returns at once.
		/// </summary>
		public static void ShowSearchResults(string pattern, IObservable<SearchedFile> results)
		{
			ShowSearchResultsAsync(pattern, results).FireAndForget();
		}

		static async Task ShowSearchResultsAsync(string pattern, IObservable<SearchedFile> results)
		{
			var shell = Extensibility.Shell();
			string title = (await shell.LocalizeAsync("${res:MainWindow.Windows.SearchResultPanel.OccurrencesOf}", CancellationToken.None))
				.Replace("${Pattern}", pattern);
			SearchResultsWriter writer = await shell.ShowSearchResultsAsync(title, CancellationToken.None);
			IDisposable subscription = results.Subscribe(new ResultsObserver(writer));
			writer.StopRequested.Register(subscription.Dispose);
		}

		sealed class ResultsObserver : IObserver<SearchedFile>
		{
			readonly SearchResultsWriter writer;

			public ResultsObserver(SearchResultsWriter writer)
			{
				this.writer = writer;
			}

			public void OnNext(SearchedFile file)
				=> writer.Add(file.Matches.Select(m => new SearchMatch(file.FileName.ToString(), m.StartOffset, m.Length)).ToList());

			public void OnError(Exception error)
			{
				writer.Dispose();
				SearchLog.Log.Warn("Find in Files failed", error);
			}

			public void OnCompleted() => writer.Dispose();
		}
		#endregion
	}
}
