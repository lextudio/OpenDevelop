using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>The in-process implementation of the OpenDevelop.Extensibility API over the <see cref="SD"/> services.</summary>
	public sealed partial class SDExtensibilityHost : IExtensibilityHost
	{
		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken)
		{
			if (request == null)
				throw new ArgumentNullException(nameof(request));
			if (request.Choices == null || request.Choices.Count == 0)
				throw new ArgumentException("A prompt needs at least one choice.", nameof(request));
			cancellationToken.ThrowIfCancellationRequested();
			string title = string.IsNullOrEmpty(request.Title) ? SD.MessageService.DefaultMessageBoxTitle : ExtensionText.Localize(request.Title);
			// The clicked button's index, or -1 when the dialog is closed without one.
			return SD.MessageService.ShowCustomDialogAsync(title, ExtensionText.Localize(request.Message), PromptIconName(request.Icon), request.DefaultChoiceIndex, request.CancelChoiceIndex,
				request.Choices.Select(ExtensionText.Localize).ToArray());
		}

		// The IDE's icon resource for a prompt icon; Alert has no icon of its own and shows the warning one.
		internal static string PromptIconName(OpenDevelop.Extensibility.Shell.PromptIcon? icon) => icon switch {
			OpenDevelop.Extensibility.Shell.PromptIcon.Information => "Icons.16x16.Information",
			OpenDevelop.Extensibility.Shell.PromptIcon.Warning or OpenDevelop.Extensibility.Shell.PromptIcon.Alert => "Icons.16x16.Warning",
			OpenDevelop.Extensibility.Shell.PromptIcon.Error => "Icons.16x16.Error",
			OpenDevelop.Extensibility.Shell.PromptIcon.Help => "Icons.16x16.Question",
			_ => null,
		};

		public Task<string> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken)
		{
			if (request == null)
				throw new ArgumentNullException(nameof(request));
			cancellationToken.ThrowIfCancellationRequested();
			string title = string.IsNullOrEmpty(request.Title) ? SD.MessageService.DefaultMessageBoxTitle : ExtensionText.Localize(request.Title);
			// A rejected text's error sits under the message.
			string message = ExtensionText.Localize(request.Message);
			if (!string.IsNullOrEmpty(request.Error))
				message += Environment.NewLine + Environment.NewLine + ExtensionText.Localize(request.Error);
			return SD.MessageService.ShowInputBoxAsync(title, message, request.DefaultText ?? "");
		}

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => { SD.FileService.OpenFile(FileName.Create(path)); }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task OpenDocumentAsync(string path, OpenDevelop.Extensibility.Documents.OpenDocumentOptions options, CancellationToken cancellationToken)
		{
			if (options == null)
				throw new ArgumentNullException(nameof(options));
			return SD.MainThread.InvokeAsync(() => {
				IViewContent view = SD.FileService.OpenFile(FileName.Create(path), options.Activate ?? true);
				ITextEditor editor = view?.GetService<ITextEditor>();
				if (editor == null)
					return;
				int length = editor.Document.TextLength;
				TextRange? visible = options.EnsureVisible ?? options.Selection;
				if (visible is { } v) {
					// JumpTo moves the caret there and scrolls it into view; the selection below may move the caret again.
					var location = editor.Document.GetLocation(Math.Min(v.Start, length));
					editor.JumpTo(location.Line, location.Column);
				}
				if (options.Selection is { } s) {
					int start = Math.Min(s.Start, length);
					editor.Select(start, Math.Min(s.Length, length - start));
				}
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task SaveDocumentAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				OpenedFile file = SD.FileService.GetOpenedFile(FileName.Create(path));
				if (file != null)
					ICSharpCode.SharpDevelop.Commands.SaveFile.Save(file);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				OpenedFile file = SD.FileService.GetOpenedFile(FileName.Create(path));
				FileName target = FileName.Create(newPath);
				if (file == null || !SD.FileService.CheckFileName(target))
					return false;
				if (FileUtility.ObservedSave(new NamedFileOperationDelegate(file.SaveToDisk), target) != FileOperationResult.OK)
					return false;
				SD.FileService.RecentOpen.AddRecentFile(target);
				return true;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				OpenedFile file = SD.FileService.GetOpenedFile(FileName.Create(path));
				FileName target = FileName.Create(newPath);
				if (file == null || target == file.FileName || !SD.FileService.CheckFileName(target))
					return false;
				return FileUtility.ObservedSave(new NamedFileOperationDelegate(file.SaveCopyToDisk), target) == FileOperationResult.OK;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => System.IO.File.Exists(path) && SD.FileService.RenameFile(path, newPath, false),
				System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task ReloadDocumentAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				OpenedFile file = SD.FileService.GetOpenedFile(FileName.Create(path));
				if (file != null && !file.IsUntitled)
					file.ReloadFromDisk();
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task SaveAllDocumentsAsync(CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll(), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<bool> CloseDocumentAsync(string path, OpenDevelop.Extensibility.Documents.SaveDocumentOption saveOption, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				FileName fileName = FileName.Create(path);
				if (saveOption == OpenDevelop.Extensibility.Documents.SaveDocumentOption.SaveIfDirty) {
					OpenedFile file = SD.FileService.GetOpenedFile(fileName);
					if (file != null && file.IsDirty)
						ICSharpCode.SharpDevelop.Commands.SaveFile.Save(file);
				}
				bool force = saveOption != OpenDevelop.Extensibility.Documents.SaveDocumentOption.PromptSave;
				// One view per pass; a view that stays open (the user cancelled the prompt) ends the loop.
				for (IViewContent view = SD.FileService.GetOpenFile(fileName); view != null; view = SD.FileService.GetOpenFile(fileName)) {
					if (view.WorkbenchWindow == null || !view.WorkbenchWindow.CloseWindow(force))
						return false;
				}
				return true;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public async Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken)
		{
			var content = await SD.FileService.GetFileContentAsync(FileName.Create(path), cancellationToken).ConfigureAwait(false);
			return content.Text;
		}

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync<IReadOnlyList<string>>(
				() => SD.FileService.OpenedFiles.Where(f => !f.IsUntitled).Select(f => f.FileName.ToString()).Where(IsDocumentFile).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
				System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public async Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			// The pad is created on the main thread; its categories are thread-safe afterwards.
			IOutputCategory category = await SD.MainThread.InvokeAsync(() => SD.OutputPad.GetOrCreateCategory(ExtensionText.Localize(displayName)), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new OutputCategorySink(category);
		}

		public Task<TextViewSnapshot> GetTextViewAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				ITextEditor editor = FindEditor(path);
				if (editor == null)
					return null;
				var document = new TextDocumentSnapshot(path, editor.Document.Text) {
					IsDirty = SD.FileService.GetOpenedFile(path)?.IsDirty ?? false,
				};
				// A rectangular selection is one range per line; extensions see each, as VS reports its selections.
				IReadOnlyList<TextRange> selections = null;
				if (editor.GetService(typeof(ICSharpCode.AvalonEdit.Editing.TextArea)) is ICSharpCode.AvalonEdit.Editing.TextArea area
				    && area.Selection is ICSharpCode.AvalonEdit.Editing.RectangleSelection rectangle)
					selections = rectangle.Segments.Select(s => new TextRange(s.StartOffset, s.Length)).ToArray();
				return new TextViewSnapshot(document, new TextRange(editor.SelectionStart, editor.SelectionLength), editor.Caret.Offset, selections);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken)
		{
			if (path == null)
				throw new ArgumentNullException(nameof(path));
			if (expectedText == null)
				throw new ArgumentNullException(nameof(expectedText));
			if (selections == null || selections.Count == 0)
				throw new ArgumentException("At least one selection is required.", nameof(selections));
			return SD.MainThread.InvokeAsync(() => {
				ITextEditor editor = FindEditor(path);
				// A closed view or changed text: the snapshot the selection refers to is gone.
				if (editor == null || editor.Document.Text != expectedText)
					throw new DocumentChangedException(path);
				if (selections.Count > 1 && TrySelectRectangle(editor, selections))
					return;
				// The editor has one selection besides a rectangle: the primary (last) range.
				TextRange primary = selections[selections.Count - 1];
				editor.Select(primary.Start, primary.Length);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		/// <summary>
		/// Selects <paramref name="ranges"/> as one rectangular selection when they are its lines: the rectangle from the
		/// first range's start to the last range's end must have exactly these ranges as its segments.
		/// </summary>
		static bool TrySelectRectangle(ITextEditor editor, IReadOnlyList<TextRange> ranges)
		{
			if (editor.GetService(typeof(ICSharpCode.AvalonEdit.Editing.TextArea)) is not ICSharpCode.AvalonEdit.Editing.TextArea area)
				return false;
			var ordered = ranges.OrderBy(r => r.Start).ToArray();
			var document = area.Document;
			var startLocation = document.GetLocation(ordered[0].Start);
			var endLocation = document.GetLocation(ordered[ordered.Length - 1].End);
			var rectangle = new ICSharpCode.AvalonEdit.Editing.RectangleSelection(area,
				new ICSharpCode.AvalonEdit.TextViewPosition(startLocation), new ICSharpCode.AvalonEdit.TextViewPosition(endLocation));
			var segments = rectangle.Segments.Select(s => new TextRange(s.StartOffset, s.Length)).ToArray();
			if (!segments.SequenceEqual(ordered))
				return false;
			area.Caret.Offset = ordered[ordered.Length - 1].End;
			area.Selection = rectangle;
			return true;
		}

		public Task<IReadOnlyDictionary<string, string>> GetEditorOptionsAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync<IReadOnlyDictionary<string, string>>(() => {
				ITextEditor editor = FindEditor(path);
				if (editor == null)
					return null;
				// Names and invariant-culture text as OpenDevelop.Extensibility's KnownDocumentOptions read them.
				var options = new Dictionary<string, string>(StringComparer.Ordinal) {
					["Tabs/TabSize"] = editor.Options.IndentationSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
					["Tabs/ConvertTabsToSpaces"] = editor.Options.ConvertTabsToSpaces ? "True" : "False",
					// The editor draws lines single-spaced.
					["TextView/LineSpacing"] = "1",
				};
				if (editor.GetService(typeof(ICSharpCode.AvalonEdit.Editing.TextArea)) is ICSharpCode.AvalonEdit.Editing.TextArea textArea)
					options["TextView/ProhibitUserInput"] = ProhibitsUserInput(textArea) ? "True" : "False";
				return options;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		/// <summary>
		/// Whether the user cannot type anywhere in the editor (KnownViewOptions.ProhibitUserInput): a read-only editor's
		/// section provider refuses insertion at the start and the end of the document.
		/// </summary>
		public static bool ProhibitsUserInput(ICSharpCode.AvalonEdit.Editing.TextArea textArea)
		{
			var provider = textArea.ReadOnlySectionProvider;
			int end = textArea.Document?.TextLength ?? 0;
			return !provider.CanInsert(0) && !provider.CanInsert(end);
		}

		public Task<IDisposable> SubscribeEditorOptionChangesAsync(Action sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			cancellationToken.ThrowIfCancellationRequested();
			// The code editor persists its whole options object under this key whenever an option changes.
			System.ComponentModel.PropertyChangedEventHandler changed = (sender, e) => {
				if (e.PropertyName == "CodeEditorOptions")
					sink();
			};
			SD.PropertyService.PropertyChanged += changed;
			return Task.FromResult<IDisposable>(new DelegateDisposable(() => SD.PropertyService.PropertyChanged -= changed));
		}

		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				var targets = PlanEdits(edits, FindEditor, editor => editor.Document.Text);
				foreach (var (editor, documentEdits) in targets) {
					using (editor.Document.OpenUndoGroup()) {
						foreach (DocumentEdit edit in documentEdits)
							editor.Document.Replace(edit.Range.Start, edit.Range.Length, edit.NewText);
					}
				}
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync<IReadOnlyList<string>>(
				() => SD.FileService.RecentOpen.RecentProjects.Select(f => f.ToString()).ToArray(),
				System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public async Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken)
		{
			// The project service needs the main thread, and the load continues on it. Switching through the joinable task
			// factory (not a dispatcher callback) keeps those continuations in this joinable task, so a caller that blocks
			// the main thread on the command (JoinableTaskFactory.Run) still lets the load finish.
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			return await SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(path), cancellationToken);
		}

		public Task<SolutionSnapshot> GetSolutionAsync(CancellationToken cancellationToken)
			=> SnapshotAsync(project => true, true, cancellationToken);

		// Only the asked-for projects are copied: their items are what makes a snapshot large.
		public Task<SolutionSnapshot> GetSolutionProjectsAsync(string[] projectPaths, Guid[] projectGuids, string capabilities, bool includeItems, CancellationToken cancellationToken)
		{
			if (projectPaths == null && projectGuids == null && capabilities == null)
				return SnapshotAsync(project => true, includeItems, cancellationToken);
			if (capabilities != null)
				OpenDevelop.Extensibility.ProjectCapability.Satisfies(capabilities, Array.Empty<string>()); // an invalid expression throws here, not per project
			return SnapshotAsync(project =>
				(projectPaths != null && project.FileName != null && projectPaths.Any(path => !string.IsNullOrEmpty(path) && FileUtility.IsEqualFileName(project.FileName.ToString(), path)))
				|| (projectGuids != null && project.IdGuid != Guid.Empty && projectGuids.Contains(project.IdGuid))
				|| (capabilities != null && OpenDevelop.Extensibility.ProjectCapability.Satisfies(capabilities,
					ProjectFileFacts.CapabilitiesOf(project))), includeItems, cancellationToken);
		}

		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			return SubscribeDocumentEventsAsync((kind, path, oldPath) => sink(kind, path), cancellationToken);
		}

		public async Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string, string> sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			EventHandler<ViewContentEventArgs> opened = (sender, e) => Post(sink, OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, e.Content?.PrimaryFileName);
			EventHandler<ViewContentEventArgs> closed = (sender, e) => Post(sink, OpenDevelop.Extensibility.Documents.DocumentEventKind.Closed, e.Content?.PrimaryFileName);
			EventHandler<FileNameEventArgs> saving = (sender, e) => Post(sink, OpenDevelop.Extensibility.Documents.DocumentEventKind.Saving, e.FileName);
			EventHandler<FileNameEventArgs> saved = (sender, e) => Post(sink, OpenDevelop.Extensibility.Documents.DocumentEventKind.Saved, e.FileName);
			// A renamed open file: the document keeps its view under the new name. A renamed folder is not a document.
			EventHandler<FileRenameEventArgs> renamed = (sender, e) => {
				if (!e.IsDirectory && IsDocumentFile(e.SourceFile) && IsDocumentFile(e.TargetFile))
					sink(OpenDevelop.Extensibility.Documents.DocumentEventKind.Renamed, e.TargetFile, e.SourceFile);
			};
			// The document shown in front: the one that was is hidden first (main thread only, so no lock).
			FileName shown = null;
			EventHandler activeChanged = (sender, e) => {
				FileName now = SD.Workbench.ActiveViewContent?.PrimaryFileName;
				if (now == shown)
					return;
				Post(sink, OpenDevelop.Extensibility.Documents.DocumentEventKind.Hidden, shown);
				shown = now;
				Post(sink, OpenDevelop.Extensibility.Documents.DocumentEventKind.Shown, now);
			};
			// The workbench events belong to the main thread; FileUtility's are static and may fire anywhere.
			await SD.MainThread.InvokeAsync(() => {
				shown = SD.Workbench.ActiveViewContent?.PrimaryFileName;
				SD.Workbench.ViewOpened += opened;
				SD.Workbench.ViewClosed += closed;
				SD.Workbench.ActiveViewContentChanged += activeChanged;
				SD.FileService.FileRenamed += renamed;
				FileUtility.FileSaving += saving;
				FileUtility.FileSaved += saved;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new DelegateDisposable(() => {
				FileUtility.FileSaving -= saving;
				FileUtility.FileSaved -= saved;
				SD.MainThread.InvokeAsyncAndForget(() => {
					SD.Workbench.ViewOpened -= opened;
					SD.Workbench.ViewClosed -= closed;
					SD.Workbench.ActiveViewContentChanged -= activeChanged;
					SD.FileService.FileRenamed -= renamed;
				});
			});
		}

		public async Task<IDisposable> SubscribeFileOperationsAsync(Action<OpenDevelop.Extensibility.Workspaces.FileOperationKind, string, string, bool> sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			EventHandler<FileEventArgs> created = (sender, e) => sink(OpenDevelop.Extensibility.Workspaces.FileOperationKind.Created, e.FileName, null, e.IsDirectory);
			EventHandler<FileEventArgs> removed = (sender, e) => sink(OpenDevelop.Extensibility.Workspaces.FileOperationKind.Deleted, e.FileName, null, e.IsDirectory);
			EventHandler<FileRenameEventArgs> copied = (sender, e) => sink(OpenDevelop.Extensibility.Workspaces.FileOperationKind.Copied, e.TargetFile, e.SourceFile, e.IsDirectory);
			EventHandler<FileRenameEventArgs> renamed = (sender, e) => sink(OpenDevelop.Extensibility.Workspaces.FileOperationKind.Renamed, e.TargetFile, e.SourceFile, e.IsDirectory);
			await SD.MainThread.InvokeAsync(() => {
				SD.FileService.FileCreated += created;
				SD.FileService.FileRemoved += removed;
				SD.FileService.FileCopied += copied;
				SD.FileService.FileRenamed += renamed;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new DelegateDisposable(() => SD.MainThread.InvokeAsyncAndForget(() => {
				SD.FileService.FileCreated -= created;
				SD.FileService.FileRemoved -= removed;
				SD.FileService.FileCopied -= copied;
				SD.FileService.FileRenamed -= renamed;
			}));
		}

		public async Task<IDisposable> RegisterItemBadgeProviderAsync(OpenDevelop.Extensibility.Workspaces.IItemBadgeProvider provider, CancellationToken cancellationToken)
		{
			if (provider == null)
				throw new ArgumentNullException(nameof(provider));
			var adapter = new ItemBadgeOverlayProvider(provider);
			IProjectBrowserOverlayService service = null;
			await SD.MainThread.InvokeAsync(() => {
				service = SD.GetService<IProjectBrowserOverlayService>();
				service?.RegisterProvider(adapter);
				service?.Invalidate();
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new DelegateDisposable(() => SD.MainThread.InvokeAsyncAndForget(() => {
				service?.UnregisterProvider(adapter);
				service?.Invalidate();
			}));
		}

		public void InvalidateItemBadges(string path)
			=> SD.MainThread.InvokeAsyncAndForget(() => SD.GetService<IProjectBrowserOverlayService>()?.Invalidate(path));

		/// <summary>Draws an extension's <see cref="OpenDevelop.Extensibility.Workspaces.ItemBadge"/>s as Solution Explorer overlays.</summary>
		sealed class ItemBadgeOverlayProvider : IProjectBrowserNodeOverlayProvider
		{
			static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Windows.Media.ImageSource> images = new System.Collections.Concurrent.ConcurrentDictionary<string, System.Windows.Media.ImageSource>(StringComparer.Ordinal);
			readonly OpenDevelop.Extensibility.Workspaces.IItemBadgeProvider provider;

			public ItemBadgeOverlayProvider(OpenDevelop.Extensibility.Workspaces.IItemBadgeProvider provider)
			{
				this.provider = provider;
			}

			OpenDevelop.Extensibility.Workspaces.ItemBadge Badge(string fullPath, bool isDirectory)
			{
				try {
					return provider.GetBadge(fullPath, isDirectory);
				} catch (Exception ex) {
					LoggingService.Warn("An extension's item badge provider failed for " + fullPath, ex);
					return null;
				}
			}

			public System.Windows.Media.ImageSource GetOverlay(string fullPath, bool isDirectory)
			{
				var badge = Badge(fullPath, isDirectory);
				if (badge == null)
					return null;
				return images.GetOrAdd(provider.GetType().FullName + "/" + badge.Key, _ => Draw(badge));
			}

			public string GetOverlayKey(string fullPath, bool isDirectory) => Badge(fullPath, isDirectory)?.Key;

			static System.Windows.Media.ImageSource Draw(OpenDevelop.Extensibility.Workspaces.ItemBadge badge)
			{
				try {
					var background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(badge.Background));
					background.Freeze();
					var drawing = new System.Windows.Media.DrawingGroup();
					drawing.Children.Add(new System.Windows.Media.GeometryDrawing(background, null, new System.Windows.Media.EllipseGeometry(new System.Windows.Point(8, 8), 7.5, 7.5)));
					drawing.Children.Add(new System.Windows.Media.GeometryDrawing(System.Windows.Media.Brushes.White, null, System.Windows.Media.Geometry.Parse(badge.Glyph)));
					drawing.Freeze();
					var image = new System.Windows.Media.DrawingImage(drawing);
					image.Freeze();
					return image;
				} catch (Exception ex) when (ex is FormatException || ex is InvalidOperationException || ex is NotSupportedException) {
					LoggingService.Warn("Item badge " + badge.Key + " has a color or glyph WPF cannot read.", ex);
					return null;
				}
			}
		}

		public async Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			// All on the main thread: editors, their documents and the workbench events belong to it.
			var attached = new Dictionary<IViewContent, Action>(); // view -> detach
			var pending = new HashSet<ITextEditor>();
			bool stopped = false;
			void Attach(IViewContent view)
			{
				ITextEditor editor = view?.GetService<ITextEditor>();
				if (editor == null || attached.ContainsKey(view))
					return;
				void Changed(object sender, EventArgs e)
				{
					// A burst of changes (typing, one edit batch) is reported once, after it, at background priority.
					if (!pending.Add(editor))
						return;
					SD.MainThread.InvokeAsyncAndForget(() => {
						pending.Remove(editor);
						if (!stopped && IsDocumentFile(editor.FileName))
							sink(editor.FileName.ToString());
					}, System.Windows.Threading.DispatcherPriority.Background);
				}
				editor.Document.TextChanged += Changed;
				attached[view] = () => editor.Document.TextChanged -= Changed;
			}
			void Detach(IViewContent view)
			{
				if (view != null && attached.Remove(view, out Action detach))
					detach();
			}
			EventHandler<ViewContentEventArgs> opened = (sender, e) => Attach(e.Content);
			EventHandler<ViewContentEventArgs> closed = (sender, e) => Detach(e.Content);
			await SD.MainThread.InvokeAsync(() => {
				foreach (IViewContent view in SD.Workbench.ViewContentCollection)
					Attach(view);
				SD.Workbench.ViewOpened += opened;
				SD.Workbench.ViewClosed += closed;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new DelegateDisposable(() => SD.MainThread.InvokeAsyncAndForget(() => {
				stopped = true;
				SD.Workbench.ViewOpened -= opened;
				SD.Workbench.ViewClosed -= closed;
				foreach (IViewContent view in attached.Keys.ToArray())
					Detach(view);
			}));
		}

		public async Task<IDisposable> SubscribeSolutionEventsAsync(Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string> sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			// Everything here runs on the main thread: the project service raises its events there, and the observed
			// solution is only read and replaced there.
			ISolution observed = null;
			var changed = new ProjectChangeCollector(path => {
				if (observed != null && observed.Projects.Any(p => p.FileName != null && FileUtility.IsEqualFileName(p.FileName.ToString(), path)))
					sink(SolutionEventKind.ProjectChanged, observed.FileName.ToString(), path);
			});
			EventHandler startupChanged = (sender, e) => {
				if (observed != null)
					sink(SolutionEventKind.StartupProjectsChanged, observed.FileName.ToString(), null);
			};
			ICSharpCode.SharpDevelop.Dom.ModelCollectionChangedEventHandler<IProject> projectsChanged = (removed, added) => {
				ISolution solution = observed;
				if (solution == null)
					return;
				string path = solution.FileName.ToString();
				foreach (IProject project in removed)
					sink(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.ProjectRemoved, path, project.FileName?.ToString());
				foreach (IProject project in added)
					sink(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.ProjectAdded, path, project.FileName?.ToString());
			};
			PropertyChangedEventHandler<ISolution> solutionChanged = (sender, e) => {
				if (observed != null) {
					observed.Projects.CollectionChanged -= projectsChanged;
					observed.StartupProjectChanged -= startupChanged;
					sink(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.Closed, observed.FileName.ToString(), null);
				}
				observed = e.NewValue;
				if (observed != null) {
					observed.Projects.CollectionChanged += projectsChanged;
					observed.StartupProjectChanged += startupChanged;
					sink(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.Opened, observed.FileName.ToString(), null);
				}
			};
			EventHandler loadingChanged = (sender, e) => {
				if (SD.ProjectService.LoadingSolution is { } loading)
					sink(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.Opening, loading.ToString(), null);
			};
			// FolderWorkspace.Changed says only that the folder changed: opening another folder replaces the open one without a
			// close of its own, so the listener is told that the old one closed first.
			string observedFolder = null;
			EventHandler folderChanged = (sender, e) => {
				string root = ICSharpCode.SharpDevelop.Project.FolderWorkspace.Root;
				if (string.Equals(root, observedFolder, StringComparison.Ordinal))
					return;
				if (observedFolder != null)
					sink(SolutionEventKind.FolderClosed, observedFolder, null);
				observedFolder = root;
				if (root != null)
					sink(SolutionEventKind.FolderOpened, root, null);
			};
			await SD.MainThread.InvokeAsync(() => {
				observed = SD.ProjectService.CurrentSolution;
				if (observed != null) {
					observed.Projects.CollectionChanged += projectsChanged;
					observed.StartupProjectChanged += startupChanged;
				}
				SD.ProjectService.CurrentSolutionChanged += solutionChanged;
				SD.ProjectService.LoadingSolutionChanged += loadingChanged;
				ICSharpCode.SharpDevelop.Project.FolderWorkspace.Changed += folderChanged;
				changed.Start();
				// A load already going on counts as one that starts now, and an open folder as one that opens now.
				loadingChanged(null, EventArgs.Empty);
				folderChanged(null, EventArgs.Empty);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new DelegateDisposable(() => SD.MainThread.InvokeAsyncAndForget(() => {
				SD.ProjectService.CurrentSolutionChanged -= solutionChanged;
				SD.ProjectService.LoadingSolutionChanged -= loadingChanged;
				ICSharpCode.SharpDevelop.Project.FolderWorkspace.Changed -= folderChanged;
				if (observed != null) {
					observed.Projects.CollectionChanged -= projectsChanged;
					observed.StartupProjectChanged -= startupChanged;
				}
				changed.Dispose();
				observed = null;
			}));
		}

		static void Post(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string, string> sink, OpenDevelop.Extensibility.Documents.DocumentEventKind kind, FileName file)
		{
			if (IsDocumentFile(file))
				sink(kind, file.ToString(), null);
		}

		/// <summary>
		/// Whether an extension is told about this document: the API names documents by the full path of their file, so a
		/// view without one (a decompiled <c>ilspy:</c> view, say) is not offered to extensions, whose calls into the
		/// documents area would reject its name.
		/// </summary>
		public static bool IsDocumentFile(string name) => !string.IsNullOrEmpty(name) && Path.IsPathFullyQualified(name);

		sealed class DelegateDisposable : IDisposable
		{
			Action dispose;

			public DelegateDisposable(Action dispose)
			{
				this.dispose = dispose;
			}

			public void Dispose() => Interlocked.Exchange(ref dispose, null)?.Invoke();
		}

		public void InvalidateCodeLens(string providerType) => ExtensionCodeLensProvider.RequestRefresh(providerType);

		/// <summary>Starts an instance of an extension's shared service and returns its pipe's name; installed by <see cref="CreateCommandFactory"/>.</summary>
		static Func<BrokeredServiceDescriptor, CancellationToken, Task<string>> serveBrokeredService;

		public Task<string> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken)
		{
			BrokeredServiceDescriptor service = serveBrokeredService == null ? null
				: BrokeredServiceDescriptor.Find(AddInTree.BuildItems<BrokeredServiceDescriptor>(BrokeredServiceDescriptor.Path, null, false), name, version);
			return service == null ? Task.FromResult<string>(null) : serveBrokeredService(service, cancellationToken);
		}

		public async Task<object> GetBrokeredServiceAsync(Type contract, string name, Version version, CancellationToken cancellationToken)
		{
			string pipe = await OpenBrokeredServiceAsync(name, version, cancellationToken).ConfigureAwait(false);
			return pipe == null ? null : await OpenDevelop.Extensibility.Remoting.BrokeredServicePipe.ConnectAsync(contract, pipe, cancellationToken).ConfigureAwait(false);
		}

		public Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken)
			=> serveBrokeredService == null ? Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>())
				: BrokeredServiceDescriptor.ServeAllAsync(
					BrokeredServiceDescriptor.FindAll(AddInTree.BuildItems<BrokeredServiceDescriptor>(BrokeredServiceDescriptor.Path, null, false), name, version),
					serveBrokeredService,
					(service, ex) => LoggingService.Error("The service " + service.Name + " " + service.Version + " did not start.", ex),
					cancellationToken);

		public async Task<IReadOnlyList<object>> GetBrokeredServicesAsync(Type contract, string name, Version version, CancellationToken cancellationToken)
			=> await OpenDevelop.Extensibility.Remoting.BrokeredServicePipe.ConnectAllAsync(contract,
				await OpenBrokeredServicesAsync(name, version, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

		public Task<object> GetInProcessServiceAsync(Type contract, CancellationToken cancellationToken)
			=> Task.FromResult(SD.Services.GetService(contract));

		public void ReportError(Exception exception)
		{
			LoggingService.Error("An OpenDevelop.Extensibility extension failed", exception);
		}

		/// <summary>
		/// Checks a workspace batch and returns the changes that do something, each with its project, before anything
		/// changes: an unknown project is an <see cref="ArgumentException"/>, a missing file to add a
		/// <see cref="FileNotFoundException"/>. A file a wildcard includes (an SDK-style project's default globs) is
		/// removed with a Remove item, as VS's project system does. Adding a
		/// file the project already contains, and removing one it does not, are dropped, as is running the custom tool of
		/// a file the project does not contain. A later change sees the effect
		/// of the earlier ones in the same batch. Every other kind of change is left to <paramref name="check"/>, which throws
		/// when it cannot be made.
		/// </summary>
		public static List<(TProject Project, ProjectChange Change)> PlanWorkspaceChanges<TProject>(IReadOnlyList<ProjectChange> changes,
			Func<string, TProject> findProject, Func<TProject, string, bool> containsFile, Func<string, bool> fileExists, Action<TProject, ProjectChange> check = null)
			where TProject : class
		{
			var plan = new List<(TProject Project, ProjectChange Change)>();
			var added = new HashSet<(TProject, string)>();
			var removed = new HashSet<(TProject, string)>();
			foreach (ProjectChange change in changes) {
				// A change to the solution names no project of it: AddProject's is not there yet.
				if (string.IsNullOrEmpty(change.ProjectPath) || change.Kind == ProjectChangeKind.AddProject) {
					check?.Invoke(null, change);
					plan.Add((null, change));
					continue;
				}
				TProject project = findProject(change.ProjectPath) ?? throw new ArgumentException("The project is not in the open solution: " + change.ProjectPath, nameof(changes));
				if (change.Kind is not (ProjectChangeKind.AddFile or ProjectChangeKind.RemoveFile or ProjectChangeKind.RunCustomTool)) {
					check?.Invoke(project, change);
					plan.Add((project, change));
					continue;
				}
				string key = FileUtility.NormalizePath(change.FilePath);
				bool contains = (containsFile(project, change.FilePath) || added.Contains((project, key))) && !removed.Contains((project, key));
				if (change.Kind == ProjectChangeKind.RunCustomTool) {
					if (contains)
						plan.Add((project, change));
					continue;
				}
				if (change.Kind == ProjectChangeKind.AddFile) {
					if (!fileExists(change.FilePath))
						throw new FileNotFoundException("The file to add does not exist.", change.FilePath);
					if (contains)
						continue;
					removed.Remove((project, key));
					added.Add((project, key));
				} else {
					if (!contains)
						continue;
					added.Remove((project, key));
					removed.Add((project, key));
				}
				plan.Add((project, change));
			}
			return plan;
		}

		public Task<byte[]> RequestVisualizerDataAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken)
			=> VisualizerObjectSources.Get(objectSourceId).TransferAsync(message, cancellationToken);

		public Task ReplaceVisualizerTargetAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken)
			=> VisualizerObjectSources.Get(objectSourceId).ReplaceAsync(message ?? throw new ArgumentNullException(nameof(message)), cancellationToken);

		/// <summary>The PropertyService key an extension setting is stored under.</summary>
		public static string SettingKey(string id) => "OpenDevelop.Extensibility.Settings." + id;

		public Task<string> ReadSettingAsync(string id, CancellationToken cancellationToken)
		{
			// Properties is thread-safe; a missing key reads as null.
			return Task.FromResult(SD.PropertyService.Get<string>(SettingKey(id), null));
		}

		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken)
		{
			// PropertyChanged is raised on the writing thread, and its listeners include WPF bindings.
			return SD.MainThread.InvokeAsync(() => SD.PropertyService.Set(SettingKey(id), value), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<IDisposable> SubscribeSettingChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			if (sink == null)
				throw new ArgumentNullException(nameof(sink));
			cancellationToken.ThrowIfCancellationRequested();
			// PropertyChanged carries the full key and is raised on the writing thread; the sink returns at once.
			string prefix = SettingKey(string.Empty);
			System.ComponentModel.PropertyChangedEventHandler changed = (sender, e) => {
				string key = e.PropertyName;
				if (key != null && key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.Ordinal))
					sink(key.Substring(prefix.Length));
			};
			SD.PropertyService.PropertyChanged += changed;
			// Raised after ResourceService has loaded the new language, so a LocalizeAsync in answer reads it.
			EventHandler languageChanged = (sender, e) => sink(IExtensibilityHost.UILanguageChangedId);
			SD.ResourceService.LanguageChanged += languageChanged;
			return Task.FromResult<IDisposable>(new DelegateDisposable(() => {
				SD.PropertyService.PropertyChanged -= changed;
				SD.ResourceService.LanguageChanged -= languageChanged;
			}));
		}

		public Task WriteSettingsAsync(IReadOnlyList<KeyValuePair<string, string>> values, CancellationToken cancellationToken)
		{
			// One main-thread step: no listener sees half of the batch.
			return SD.MainThread.InvokeAsync(() => {
				foreach (KeyValuePair<string, string> value in values)
					SD.PropertyService.Set(SettingKey(value.Key), value.Value);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		/// <summary>
		/// Checks a batch before anything changes, so it is applied whole or not at all: every file must be open in an
		/// editor whose text is still its snapshot's (else <see cref="DocumentChangedException"/>), and no editor may be
		/// reached under two paths (else <see cref="ArgumentException"/>). Files are grouped by their exact path, as
		/// the contracts validate them; two spellings of one file (A.cs and a.cs on a case-insensitive file system)
		/// resolve to one editor and are rejected rather than applied with offsets the other made stale.
		/// Returns each editor with its edits in <see cref="OrderForApplication"/> order.
		/// </summary>
		public static List<(TEditor Editor, DocumentEdit[] Edits)> PlanEdits<TEditor>(IReadOnlyList<DocumentEdit> edits, Func<string, TEditor> findEditor, Func<TEditor, string> textOf) where TEditor : class
		{
			var targets = new List<(TEditor Editor, DocumentEdit[] Edits)>();
			foreach (var group in edits.GroupBy(e => e.Document.FilePath, StringComparer.Ordinal)) {
				TEditor editor = findEditor(group.Key);
				TextDocumentSnapshot snapshot = group.First().Document;
				if (editor == null || !string.Equals(textOf(editor), snapshot.Text, StringComparison.Ordinal))
					throw new DocumentChangedException(group.Key);
				if (targets.Any(t => ReferenceEquals(t.Editor, editor)))
					throw new ArgumentException("A batch edits " + group.Key + " under two paths.", nameof(edits));
				targets.Add((editor, OrderForApplication(group)));
			}
			return targets;
		}

		/// <summary>
		/// The order in which one document's non-overlapping edits are applied: descending start, so each edit leaves the
		/// offsets of the ones still to come unchanged; at one start the longer range first, so a replacement of
		/// [X, X+n) is applied before an insertion at X, which then lands in front of the replacement text.
		/// </summary>
		public static DocumentEdit[] OrderForApplication(IEnumerable<DocumentEdit> edits)
		{
			return edits.OrderByDescending(e => e.Range.Start).ThenByDescending(e => e.Range.Length).ToArray();
		}

		/// <summary>The text editor showing the file, or null. Main thread only.</summary>
		static ITextEditor FindEditor(string path)
		{
			return SD.FileService.GetOpenFile(FileName.Create(path))?.GetService<ITextEditor>();
		}

		sealed class OutputCategorySink : IOutputChannelSink
		{
			readonly IOutputCategory category;

			public OutputCategorySink(IOutputCategory category)
			{
				this.category = category;
			}

			public void Write(string text) => category.AppendText(text);
		}

		public async Task<DialogResult> ShowDialogAsync(object dataContext, string xaml, string title, DialogOption options, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			return ExtensionDialog.Show(dataContext, xaml, ExtensionText.Localize(title), options, cancellationToken);
		}

		public Task SetStatusBarItemAsync(StatusBarItemInfo item, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(item);
			return SD.MainThread.InvokeAsync(() => ExtensionStatusBarItems.Set(item), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => ExtensionStatusBarItems.Remove(id), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);

		public Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(runEvent);
			ExtensionTestProvider.Dispatch(runEvent);
			return Task.CompletedTask;
		}

		public Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken)
		{
			ArgumentException.ThrowIfNullOrEmpty(projectPath);
			ExtensionTestProvider.Invalidate(projectPath);
			return Task.CompletedTask;
		}

		public Task ExecuteIdeCommandAsync(IdeCommand command, CancellationToken cancellationToken)
		{
			// The menu commands show modal dialogs; the task completes when they close.
			return SD.MainThread.InvokeAsync(() => {
				switch (command) {
					case IdeCommand.OpenSolution:
						new ICSharpCode.SharpDevelop.Project.Commands.LoadSolution().Run();
						break;
					case IdeCommand.NewSolution:
						new ICSharpCode.SharpDevelop.Project.Commands.CreateNewSolution().Run();
						break;
					case IdeCommand.ShowOptions:
						ICSharpCode.SharpDevelop.Commands.OptionsCommand.ShowOptions();
						break;
					default:
						throw new ArgumentOutOfRangeException(nameof(command));
				}
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		// As in VS, closing a docked tool window hides it (it keeps its state and reopens where it was).
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> HideToolWindowAsync(toolWindowType, cancellationToken);

		public Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				PadDescriptor pad = SD.Workbench.GetPad(toolWindowType);
				if (pad != null)
					SD.Workbench.HidePad(pad);
				else
					ExtensionDocumentView.Find(toolWindowType)?.WorkbenchWindow?.CloseWindow(true);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => SD.FileService.RecentOpen.RemoveRecentProject(FileName.Create(path)),
				System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<OpenDevelop.Extensibility.Workspaces.DotNetSdkSnapshot> GetDotNetSdkAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			// Discovery reads the disk: off the caller's thread.
			return Task.Run(() => {
				var sdk = ICSharpCode.SharpDevelop.Project.Sdk.DotNetSdkService.ResolveEffectiveSdk();
				return sdk == null || string.IsNullOrEmpty(sdk.DotnetExecutablePath) ? null
					: new OpenDevelop.Extensibility.Workspaces.DotNetSdkSnapshot(sdk.RootPath, sdk.DotnetExecutablePath, sdk.HighestSdkVersion ?? "");
			}, cancellationToken);
		}

		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken)
			=> RegisterLanguageServerAsync(registration, null, cancellationToken);

		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, OpenDevelop.Extensibility.Languages.ILanguageServerClient client, CancellationToken cancellationToken)
		{
			if (registration == null)
				throw new ArgumentNullException(nameof(registration));
			cancellationToken.ThrowIfCancellationRequested();
			// The same wiring a legacy language add-in did at Autostart: the launch spec for the shared LSP client, and the
			// registry entry that makes the editor's language features ask it. Both last for the session.
			string pipeName = registration.PipeName;
			if (registration.XamlRuntime != null) {
				// XamlBinding's one ".xaml" resolver routes each file to its runtime's server.
				ICSharpCode.SharpDevelop.LanguageServices.Xaml.XamlLanguageServers.RegisterCommand(registration.XamlRuntime,
					registration.Executable, registration.WorkingDirectory, registration.Arguments.ToArray());
				return Task.CompletedTask;
			}
			object initializationOptions = registration.InitializationOptions == null ? null
				: System.Text.Json.JsonDocument.Parse(registration.InitializationOptions).RootElement.Clone();
			System.Text.Json.JsonElement? settings = registration.Settings == null ? null
				: System.Text.Json.JsonDocument.Parse(registration.Settings).RootElement.Clone();
			var spec = pipeName == null
				? new ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServerLaunchSpec(registration.LanguageId, registration.Executable, registration.WorkingDirectory, registration.Arguments.ToArray()) {
					InitializationOptions = initializationOptions,
					Settings = settings,
					RestartOnSettingsChange = registration.RestartOnSettingsChange,
					StartsInWorkspace = registration.StartsInWorkspace,
					EnvironmentVariablesToRemove = registration.EnvironmentVariablesToRemove?.ToArray() ?? Array.Empty<string>(),
					Environment = registration.Environment == null ? new Dictionary<string, string>() : new Dictionary<string, string>(registration.Environment),
					SupportsCompletionSnippets = registration.SupportsCompletionSnippets,
					ClientRequestHandlers = ClientRequestHandlers(registration, client),
					ClientNotificationHandlers = ClientNotificationHandlers(registration, client),
					CompanionFeatures = CompanionFeatures(registration),
				}
				// An extension's LanguageServerProvider: each server session is a connection to the pipe the extension serves.
				: new ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServerLaunchSpec(registration.LanguageId, "pipe:" + pipeName) {
					InitializationOptions = initializationOptions,
					Settings = settings,
					SupportsCompletionSnippets = registration.SupportsCompletionSnippets,
					ClientRequestHandlers = ClientRequestHandlers(registration, client),
					ClientNotificationHandlers = ClientNotificationHandlers(registration, client),
					CompanionFeatures = CompanionFeatures(registration),
					ConnectAsync = InMemoryLanguageServers.Enabled ? ct => InMemoryLanguageServers.ConnectAsync(pipeName, this, ct) : async ct => {
						var client = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
						try {
							// A gone extension process leaves nothing to connect to: give up rather than wait for ever.
							await client.ConnectAsync(10000, ct).ConfigureAwait(false);
						} catch {
							client.Dispose();
							throw;
						}
						return client;
					},
				};
			var services = SD.GetRequiredService<ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceRegistry>();
			// A companion joins the main language server; it takes the editor's language features only for files that have
			// no language service yet, where it serves alone. Beside a service that is not a language server (the IDE's own
			// C# and Visual Basic) it is not used.
			bool companion = registration.CompanionFeatures != null;
			foreach (string extension in registration.Extensions) {
				ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.RegisterExtension(extension, spec);
				if (!companion || !services.IsRegistered(extension))
					services.RegisterExtension(extension, ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.GetService);
			}
			foreach (string glob in registration.FileNamePatterns ?? Array.Empty<string>()) {
				string pattern = OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern(glob).FileNamePattern;
				ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.RegisterFileNamePattern(pattern, spec);
				services.RegisterFileNamePattern(pattern, ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.GetService);
			}
			return Task.CompletedTask;
		}

		static ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCompanionFeatures? CompanionFeatures(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration)
			=> registration.CompanionFeatures is { } features ? (ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCompanionFeatures)(int)features : null;

		static IReadOnlyDictionary<string, Func<System.Text.Json.JsonElement, CancellationToken, Task<System.Text.Json.JsonElement?>>> ClientRequestHandlers(
			OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, OpenDevelop.Extensibility.Languages.ILanguageServerClient client)
		{
			if (client == null || registration.ClientRequests is not { Count: > 0 } requests)
				return null;
			var handlers = new Dictionary<string, Func<System.Text.Json.JsonElement, CancellationToken, Task<System.Text.Json.JsonElement?>>>(StringComparer.Ordinal);
			foreach (string method in requests.Distinct(StringComparer.Ordinal)) {
				string name = method;
				handlers[name] = async (parameters, cancellationToken) => {
					string result = await client.HandleRequestAsync(name, parameters.GetRawText(), cancellationToken).ConfigureAwait(false);
					// null is "no result"; the text "null" a JSON null.
					return result == null ? null : System.Text.Json.JsonDocument.Parse(result).RootElement.Clone();
				};
			}
			return handlers;
		}

		static IReadOnlyDictionary<string, Action<System.Text.Json.JsonElement>> ClientNotificationHandlers(
			OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, OpenDevelop.Extensibility.Languages.ILanguageServerClient client)
		{
			if (client == null || registration.ClientNotifications is not { Count: > 0 } notifications)
				return null;
			var handlers = new Dictionary<string, Action<System.Text.Json.JsonElement>>(StringComparer.Ordinal);
			foreach (string method in notifications.Distinct(StringComparer.Ordinal)) {
				string name = method;
				handlers[name] = parameters => {
					try {
						client.HandleNotification(name, parameters.GetRawText());
					} catch (Exception ex) {
						LoggingService.Warn("A language server client failed on " + name + ": " + ex.Message);
					}
				};
			}
			return handlers;
		}

		// Document requests for extensions: the servers they reached, and the subscribers to those servers' notifications by
		// extension. A server is hooked once, when a request first reaches it, and stays hooked for the session.
		readonly object serverNotificationGate = new();
		readonly Dictionary<ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspLanguageService, HashSet<string>> hookedServers = new();
		readonly Dictionary<string, List<Action<string, string>>> serverNotificationSinks = new(StringComparer.OrdinalIgnoreCase);

		ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspLanguageService ServerFor(string filePath)
		{
			var service = ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.GetService(filePath);
			if (service == null)
				return null;
			string extension = System.IO.Path.GetExtension(filePath);
			lock (serverNotificationGate) {
				if (!hookedServers.TryGetValue(service, out var extensions)) {
					hookedServers.Add(service, extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
					service.ServerNotification += (method, parameters) => OnServerNotification(service, method, parameters);
				}
				extensions.Add(extension);
			}
			return service;
		}

		void OnServerNotification(ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspLanguageService service, string method, System.Text.Json.JsonElement parameters)
		{
			// Diagnostics for a document version older than the one last sent are stale.
			if (method == "textDocument/publishDiagnostics"
				&& parameters.ValueKind == System.Text.Json.JsonValueKind.Object
				&& parameters.TryGetProperty("uri", out var uri) && uri.ValueKind == System.Text.Json.JsonValueKind.String
				&& parameters.TryGetProperty("version", out var version) && version.ValueKind == System.Text.Json.JsonValueKind.Number
				&& version.TryGetInt32(out int documentVersion) && !service.IsDocumentVersionCurrent(uri.GetString(), documentVersion))
				return;
			Action<string, string>[] sinks;
			lock (serverNotificationGate) {
				if (!hookedServers.TryGetValue(service, out var extensions))
					return;
				sinks = extensions.SelectMany(e => serverNotificationSinks.TryGetValue(e, out var list) ? list : Enumerable.Empty<Action<string, string>>()).Distinct().ToArray();
			}
			if (sinks.Length == 0)
				return;
			string text = parameters.GetRawText();
			foreach (var sink in sinks) {
				try {
					sink(method, text);
				} catch (Exception ex) {
					LoggingService.Warn("A language server notification subscriber failed on " + method + ": " + ex.Message);
				}
			}
		}

		public async Task<string> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var service = ServerFor(filePath);
			if (service == null)
				return null;
			using var parameters = System.Text.Json.JsonDocument.Parse(parametersJson);
			var result = await service.RequestDocumentAsync(new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(filePath), text, method,
				parameters.RootElement.Clone(), cancellationToken).ConfigureAwait(false);
			return result?.GetRawText();
		}

		public Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var service = ServerFor(filePath);
			return service == null ? Task.CompletedTask : service.CloseDocumentAsync(filePath);
		}

		public Task<IDisposable> SubscribeLanguageServerNotificationsAsync(string extension, Action<string, string> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			cancellationToken.ThrowIfCancellationRequested();
			lock (serverNotificationGate) {
				if (!serverNotificationSinks.TryGetValue(extension, out var list))
					serverNotificationSinks.Add(extension, list = new List<Action<string, string>>());
				list.Add(sink);
			}
			return Task.FromResult<IDisposable>(new DelegateDisposable(() => {
				lock (serverNotificationGate) {
					if (serverNotificationSinks.TryGetValue(extension, out var list))
						list.Remove(sink);
				}
			}));
		}

		public Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			ICSharpCode.SharpDevelop.LanguageServices.OpenLens.LanguageOpenLensProvider.Register(providerId, extension);
			return Task.CompletedTask;
		}

		public Task SetLanguageServerDiagnosticsAsync(string filePath, string publishDiagnosticsJson, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var service = ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.GetService(filePath);
			if (service == null)
				return Task.CompletedTask;
			string uri = new Uri(System.IO.Path.GetFullPath(filePath)).AbsoluteUri;
			if (publishDiagnosticsJson == null) {
				service.ClearExternalDiagnostics(uri);
				return Task.CompletedTask;
			}
			// They are the file's, whatever uri the caller wrote.
			var parameters = System.Text.Json.Nodes.JsonNode.Parse(publishDiagnosticsJson)!.AsObject();
			parameters["uri"] = uri;
			service.PublishExternalDiagnostics(System.Text.Json.JsonSerializer.SerializeToElement(parameters));
			return Task.CompletedTask;
		}

				// Reporter name -> file -> the tasks it shows there. Main thread only.
		readonly Dictionary<string, Dictionary<string, List<SDTask>>> extensionDiagnostics = new(StringComparer.Ordinal);

		public Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<OpenDevelop.Extensibility.Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken)
		{
			if (reporterName == null)
				throw new ArgumentNullException(nameof(reporterName));
			if (filePath == null)
				throw new ArgumentNullException(nameof(filePath));
			if (diagnostics == null)
				throw new ArgumentNullException(nameof(diagnostics));
			var fileName = FileName.Create(filePath);
			return SD.MainThread.InvokeAsync(() => {
				if (!extensionDiagnostics.TryGetValue(reporterName, out var files))
					extensionDiagnostics[reporterName] = files = new Dictionary<string, List<SDTask>>(StringComparer.OrdinalIgnoreCase);
				if (files.TryGetValue(filePath, out var shown)) {
					// TaskService.Remove ignores a task a build already cleared from the list.
					foreach (var task in shown)
						TaskService.Remove(task);
					files.Remove(filePath);
				}
				if (diagnostics.Count == 0)
					return;
				// The Error List and the ErrorPainter squiggles both follow TaskService, so one task per diagnostic
				// shows it in both places.
				var tasks = diagnostics.Select(d => new SDTask(fileName, DescribeDiagnostic(d), d.Column + 1, d.Line + 1, TaskTypeFor(d.Severity)) { Tag = reporterName, HelpLink = d.HelpLink }).ToList();
				TaskService.AddRange(tasks);
				files[filePath] = tasks;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		static string DescribeDiagnostic(OpenDevelop.Extensibility.Languages.DocumentDiagnostic diagnostic)
		{
			string prefix = string.IsNullOrEmpty(diagnostic.ErrorCode) ? "" : diagnostic.ErrorCode + ": ";
			string suffix = string.IsNullOrEmpty(diagnostic.ProviderName) ? "" : " (" + diagnostic.ProviderName + ")";
			return prefix + ExtensionText.Localize(diagnostic.Message) + suffix;
		}

		static TaskType TaskTypeFor(OpenDevelop.Extensibility.Languages.DiagnosticSeverity severity) => severity switch {
			OpenDevelop.Extensibility.Languages.DiagnosticSeverity.Error => TaskType.Error,
			OpenDevelop.Extensibility.Languages.DiagnosticSeverity.Warning => TaskType.Warning,
			_ => TaskType.Message,
		};

		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => SD.Clipboard.SetText(text), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public async Task OpenTerminalAsync(TerminalRequest request, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			var terminal = SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Gui.ITerminalHost)) as ICSharpCode.SharpDevelop.Gui.ITerminalHost
				?? throw new InvalidOperationException("The integrated Terminal add-in is unavailable.");
			await terminal.OpenTerminalAsync(new ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest {
				Executable = request.Executable,
				Arguments = request.Arguments,
				WorkingDirectory = request.WorkingDirectory,
				Title = request.Title,
				SessionKey = request.SessionKey,
				Environment = request.Environment ?? new Dictionary<string, string>(),
			});
		}

		public async Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			var terminal = SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Gui.ITerminalHost)) as ICSharpCode.SharpDevelop.Gui.ITerminalHost
				?? throw new InvalidOperationException("The integrated Terminal add-in is unavailable.");
			return terminal.SendText(sessionKey, text);
		}

		public Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var element = System.Text.Json.JsonDocument.Parse(settings).RootElement.Clone();
			ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.SetSettings(languageId, element);
			return Task.CompletedTask;
		}

		public Task<string> ShowFolderPickerAsync(string title, string initialDirectory, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
				if (!string.IsNullOrEmpty(initialDirectory) && System.IO.Directory.Exists(initialDirectory))
					dialog.InitialDirectory = initialDirectory;
				return dialog.ShowDialog() == true ? dialog.FolderName : null;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task SetCommandStateAsync(string commandType, CommandState state, bool? value, CancellationToken cancellationToken)
		{
			// Commands report whenever something they depend on changes, mostly the state they already have.
			if (!ExtensionCommandStates.Set(commandType, state, value))
				return Task.CompletedTask;
			return SD.MainThread.InvokeAsync(() => ExtensionCommandStates.RaiseChanged(commandType), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken)
		{
			// Menus build the anchor's items when they open, so the next opening shows the new list.
			ExtensionDynamicCommands.Set(anchorType, commands);
			return Task.CompletedTask;
		}

		public Task<IReadOnlyList<string>> ShowFileDialogAsync(FileDialogRequest request, CancellationToken cancellationToken)
		{
			if (request == null)
				throw new ArgumentNullException(nameof(request));
			if (TestDialogAnswers.TryDequeue(TestDialogAnswers.Files, out var answer))
				return Task.FromResult<IReadOnlyList<string>>(answer.Length > 0 ? answer : null);
			return SD.MainThread.InvokeAsync<IReadOnlyList<string>>(() => {
				Microsoft.Win32.FileDialog dialog = request.Kind == FileDialogKind.Save
					? new Microsoft.Win32.SaveFileDialog { OverwritePrompt = true }
					: new Microsoft.Win32.OpenFileDialog { Multiselect = request.Kind == FileDialogKind.OpenMultiple, CheckFileExists = true };
				if (!string.IsNullOrEmpty(request.Title))
					dialog.Title = request.Title;
				if (!string.IsNullOrEmpty(request.InitialDirectory) && System.IO.Directory.Exists(request.InitialDirectory))
					dialog.InitialDirectory = request.InitialDirectory;
				if (!string.IsNullOrEmpty(request.InitialFileName))
					dialog.FileName = request.InitialFileName;
				if (!string.IsNullOrEmpty(request.Filter)) {
					dialog.Filter = request.Filter;
					dialog.FilterIndex = request.FilterIndex + 1; // 1-based
				}
				if (dialog.ShowDialog(SD.Workbench?.MainWindow) != true)
					return null;
				return dialog.FileNames;
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public Task<IProgressSink> StartProgressAsync(string workDisplayName, bool cancellable, Action onCanceled, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(workDisplayName))
				throw new ArgumentException("The work needs a display name.", nameof(workDisplayName));
			if (onCanceled == null)
				throw new ArgumentNullException(nameof(onCanceled));
			workDisplayName = ExtensionText.Localize(workDisplayName);
			return SD.MainThread.InvokeAsync<IProgressSink>(() => {
				var cancellation = new CancellationTokenSource();
				IProgressMonitor monitor = cancellable
					? SD.StatusBar.CreateCancellableProgressMonitor(cancellation)
					: SD.StatusBar.CreateProgressMonitor();
				monitor.TaskName = workDisplayName;
				if (cancellable)
					cancellation.Token.Register(onCanceled);
				return new StatusBarProgressSink(monitor, workDisplayName);
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		/// <summary>An extension's progress as a status bar progress monitor (which may be updated from any thread).</summary>
		sealed class StatusBarProgressSink : IProgressSink
		{
			readonly IProgressMonitor monitor;
			readonly string workDisplayName;
			int disposed;

			public StatusBarProgressSink(IProgressMonitor monitor, string workDisplayName)
			{
				this.monitor = monitor;
				this.workDisplayName = workDisplayName;
			}

			public void Report(int? percentComplete, string description)
			{
				if (Volatile.Read(ref disposed) != 0)
					return;
				if (percentComplete.HasValue)
					monitor.Progress = percentComplete.Value / 100.0;
				monitor.TaskName = string.IsNullOrEmpty(description) ? workDisplayName : workDisplayName + ": " + description;
			}

			public void Dispose()
			{
				if (Interlocked.Exchange(ref disposed, 1) != 0)
					return;
				// The source is not disposed: the status bar's cancel button may still reach it.
				monitor.Dispose();
			}
		}

		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken)
		{
			TrustCapability trust = capability switch {
				OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.ExecuteBuild => TrustCapability.ExecuteBuild,
				OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.RunProgram => TrustCapability.RunProgram,
				OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.LaunchTerminal => TrustCapability.LaunchTerminal,
				_ => throw new ArgumentOutOfRangeException(nameof(capability)),
			};
			return Task.FromResult(WorkspaceTrust.IsAllowed(trust));
		}

		public async Task<OpenDevelop.Extensibility.Hosting.ISearchResultsSink> ShowSearchResultsAsync(string title, Action onStopped, CancellationToken cancellationToken)
		{
			if (title == null)
				throw new ArgumentNullException(nameof(title));
			if (onStopped == null)
				throw new ArgumentNullException(nameof(onStopped));
			var results = new ExtensionSearchResults(onStopped);
			await SD.MainThread.InvokeAsync(() => {
				ICSharpCode.SharpDevelop.Editor.Search.SearchResultsHost.Current.ShowSearchResults(title, results);
				ICSharpCode.SharpDevelop.Editor.Search.SearchResultsHost.Current.BringToFront();
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return results;
		}

		/// <summary>
		/// An extension's search results as the Search Results window reads them: matches become highlighted
		/// <see cref="ICSharpCode.SharpDevelop.Editor.Search.SearchedFile"/>s, one per file of each batch, as Find in Files makes them.
		/// </summary>
		sealed class ExtensionSearchResults : OpenDevelop.Extensibility.Hosting.ISearchResultsSink, IObservable<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile>
		{
			readonly object gate = new object();
			readonly Action onStopped;
			readonly List<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile> sent = new List<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile>();
			IObserver<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile> observer;
			Task last = Task.CompletedTask;
			bool completed;

			public ExtensionSearchResults(Action onStopped)
			{
				this.onStopped = onStopped;
			}

			public IDisposable Subscribe(IObserver<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile> observer)
			{
				ICSharpCode.SharpDevelop.Editor.Search.SearchedFile[] earlier;
				bool done;
				lock (gate) {
					this.observer = observer;
					earlier = sent.ToArray();
					done = completed;
				}
				foreach (var file in earlier)
					observer.OnNext(file);
				if (done)
					observer.OnCompleted();
				// The window's stop button (and replacing the results) disposes the subscription.
				return new DelegateDisposable(() => {
					bool stop;
					lock (gate) {
						stop = !completed;
						this.observer = null;
					}
					if (stop)
						onStopped();
				});
			}

			public void Add(IReadOnlyList<OpenDevelop.Extensibility.Shell.SearchMatch> matches)
			{
				if (matches == null)
					throw new ArgumentNullException(nameof(matches));
				var batch = matches.ToArray();
				lock (gate) {
					if (completed)
						return;
					// In order, off the caller's thread: reading a file can wait for the main thread.
					last = last.ContinueWith(_ => Publish(batch), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
				}
			}

			void Publish(OpenDevelop.Extensibility.Shell.SearchMatch[] batch)
			{
				foreach (var group in batch.GroupBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase)) {
					ICSharpCode.SharpDevelop.Editor.Search.SearchedFile file;
					try {
						file = Build(FileName.Create(group.Key), group.ToList());
					} catch (Exception ex) {
						LoggingService.Warn("Could not show an extension's search results in " + group.Key, ex);
						continue;
					}
					if (file == null)
						continue;
					IObserver<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile> target;
					lock (gate) {
						sent.Add(file);
						target = observer;
					}
					target?.OnNext(file);
				}
			}

			static ICSharpCode.SharpDevelop.Editor.Search.SearchedFile Build(FileName fileName, List<OpenDevelop.Extensibility.Shell.SearchMatch> matches)
			{
				ICSharpCode.AvalonEdit.Document.ITextSource source = SD.FileService.GetFileContent(fileName);
				var document = new ICSharpCode.AvalonEdit.Document.ReadOnlyDocument(source, fileName);
				var results = new List<ICSharpCode.SharpDevelop.Editor.Search.SearchResultMatch>();
				using (var highlighter = SD.EditorControlService.CreateHighlighter(document)) {
					highlighter.BeginHighlighting();
					foreach (var match in matches.OrderBy(m => m.Offset)) {
						if (match.Offset + match.Length > document.TextLength)
							continue; // the file changed since the extension read it
						var start = document.GetLocation(match.Offset);
						var end = document.GetLocation(match.Offset + match.Length);
						var builder = ICSharpCode.SharpDevelop.Editor.Search.SearchResultFactory.CreateInlineBuilder(start, end, document, highlighter);
						results.Add(new ICSharpCode.SharpDevelop.Editor.Search.SearchResultMatch(fileName, start, end, match.Offset, match.Length, builder, highlighter.DefaultTextColor));
					}
				}
				return results.Count == 0 ? null : new ICSharpCode.SharpDevelop.Editor.Search.SearchedFile(fileName, results);
			}

			public void Dispose()
			{
				Task pending;
				lock (gate) {
					if (completed)
						return;
					completed = true;
					pending = last;
				}
				pending.ContinueWith(_ => {
					IObserver<ICSharpCode.SharpDevelop.Editor.Search.SearchedFile> target;
					lock (gate)
						target = observer;
					target?.OnCompleted();
				}, TaskScheduler.Default);
			}
		}

		// Only ${res:...} tags: StringParser's other tags (properties, environment variables, dates) are not offered to
		// extensions, whose text may come from files or users.
		public Task<string> LocalizeAsync(string text, CancellationToken cancellationToken)
		{
			if (text == null)
				throw new ArgumentNullException(nameof(text));
			cancellationToken.ThrowIfCancellationRequested();
			string result = System.Text.RegularExpressions.Regex.Replace(text, @"\$\{res:([^}]+)\}", m => {
				try {
					return ResourceService.GetString(m.Groups[1].Value);
				} catch (ResourceNotFoundException) {
					return m.Value;
				}
			});
			return Task.FromResult(result);
		}

		public Task<ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			ShellProduct product = ShellProduct.Current;
			return Task.FromResult(product == null
				? new ProductInfo("OpenDevelop", RevisionClass.FullVersion, ProductCopyright.Notice)
				: new ProductInfo(product.Name, product.Version, product.Publisher));
		}

		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				PadDescriptor pad = SD.Workbench.GetPad(toolWindowType);
				if (pad == null) {
					// A tool window placed in the document area is a view, not a pad.
					if (!ExtensionDocumentView.Show(toolWindowType))
						throw new ArgumentException("No tool window " + toolWindowType + " is registered.");
					return;
				}
				// The pad gets the keyboard also without "activate"; BringPadToFront(false) would leave it where it is.
				pad.BringPadToFront();
			}, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		/// <summary>
		/// Creates the factory the IDE installs as <see cref="CommandWrapper.AddInTypeCommandCreator"/>: commands run as
		/// joinable tasks on the thread pool, and their exceptions are shown to the user. Extensions that do not require
		/// in-process hosting run in the add-in host deployed next to the IDE (ExtensibilityHost/), started with the
		/// running runtime's dotnet; when it was not deployed they run in process, with a warning in the log.
		/// An <see cref="OpenDevelop.Extensibility.Remoting.IExtensionProcessStarter"/> among the services replaces that host.
		/// </summary>
		public static ExtensionCommandFactory CreateCommandFactory()
		{
			OpenDevelop.Extensibility.ExtensionLog.Listener = new LoggingServiceTraceListener();
			var starter = SD.GetService<OpenDevelop.Extensibility.Remoting.IExtensionProcessStarter>() ?? new DeployedAddInHost();
			bool canStart = starter.CanStart;
			if (!canStart)
				LoggingService.Warn("OpenDevelop.Extensibility add-in host not deployed next to the IDE; extensions run in process.");
			var remoteHost = new JoinedExtensibilityHost(new SDExtensibilityHost(), SD.MainThread.JoinableTaskContext);
			var ideHost = new SDExtensibilityHost();
			OpenDevelop.Extensibility.OpenDevelopExtensibility extensibility = ExtensibilityHosting.CreateExtensibility(ideHost);
			var factory = new ExtensionCommandFactory(
				ideHost,
				caller => new ClientContext(SD.Workbench?.ActiveViewContent?.PrimaryFileName, caller, extensibility),
				work => SD.JoinableTaskFactory.RunAsync(async () => {
					await TaskScheduler.Default;
					await work();
				}).Task,
				ex => SD.MessageService.ShowException(ex),
				!canStart ? null : async (assembly, host, cancellationToken) => {
					LoggingService.Info("Starting the add-in host for " + assembly.Location);
					if (TestMode.IsActive && int.TryParse(Environment.GetEnvironmentVariable("OD_TEST_EXTENSION_HOST_DELAY"), out int delay))
						await Task.Delay(delay, cancellationToken).ConfigureAwait(false); // a slow machine, for tests
					return await starter.StartAsync(assembly, remoteHost, cancellationToken).ConfigureAwait(false);
				},
				() => remoteHost.Collection.Join(),
				action => SD.MainThread.InvokeAsyncAndForget(action));
			SD.ShutdownService.ShutdownToken.Register(factory.ShutDown);
			serveBrokeredService = factory.ServeBrokeredServiceAsync;
			// A provider's Notify* call refreshes its open options pages.
			factory.ExternalSettingsChanged += type => SD.MainThread.InvokeAsyncAndForget(() => { _ = ExternalSettingsPage.Refresh(type); });
			return factory;
		}

		sealed class DeployedAddInHost : OpenDevelop.Extensibility.Remoting.IExtensionProcessStarter
		{
			readonly string hostAssembly = TryResolveAddInHostPath();

			public bool CanStart => hostAssembly != null;

			public Task<OpenDevelop.Extensibility.Remoting.ExtensionProcessHost> StartAsync(System.Reflection.Assembly extension, IExtensibilityHost host, CancellationToken cancellationToken)
				=> OpenDevelop.Extensibility.Remoting.ExtensionProcessHost.StartAsync(
					OpenDevelop.Extensibility.Remoting.ExtensionProcessHost.DotnetOfRunningRuntime(), hostAssembly, extension.Location, host, cancellationToken);
		}

		/// <summary>The add-in host deployed by SharpDevelop.csproj (DeployExtensibilityHostRuntime), or null.</summary>
		public static string TryResolveAddInHostPath()
		{
			string directory = Path.GetDirectoryName(typeof(SDExtensibilityHost).Assembly.Location);
			if (string.IsNullOrEmpty(directory))
				return null;
			string candidate = Path.Combine(directory, "ExtensibilityHost", "OpenDevelop.Extensibility.AddInHost.dll");
			return File.Exists(candidate) ? candidate : null;
		}

		/// <summary>
		/// The path a menu's caller stands for: a Solution Explorer node (<see cref="ISelectedPathSource"/>) or a text
		/// editor; null for any other caller, where the selection is the active document.
		/// </summary>
		public static string SelectedPathOf(object caller)
		{
			switch (caller) {
				case ISelectedPathSource source:
					return string.IsNullOrEmpty(source.SelectedPath) ? null : source.SelectedPath;
				case ITextEditor editor:
					return editor.FileName?.ToString();
				default:
					return null;
			}
		}

		/// <summary>The context captured on the UI thread when the command was invoked.</summary>
		sealed class ClientContext : IClientContext
		{
			readonly string activeDocumentPath;
			readonly string selectedPath;

			public ClientContext(FileName activeDocument, object caller, OpenDevelop.Extensibility.OpenDevelopExtensibility extensibility)
			{
				Extensibility = extensibility;
				Caller = caller;
				activeDocumentPath = IsDocumentFile(activeDocument) ? activeDocument.ToString() : null;
				string selected = SelectedPathOf(caller);
				selectedPath = IsDocumentFile(selected) ? selected : activeDocumentPath;
			}

			public Task<string> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(activeDocumentPath);

			public Task<string> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(selectedPath);

			public object Caller { get; }

			public OpenDevelop.Extensibility.OpenDevelopExtensibility Extensibility { get; }
		}

		/// <summary>
		/// For an in-process extension's command: the object its menu was shown for (a Solution Explorer node's context, a
		/// text editor, a debugger module), or null. The IDE's own types, so only an extension with RequiresInProcessHosting
		/// can use it.
		/// </summary>
		public static object CallerOf(IClientContext context) => (context as ClientContext)?.Caller;

	/// <summary>Sends what extensions write to their <see cref="OpenDevelop.Extensibility.ExtensionLog"/> trace sources to the IDE's log.</summary>
	sealed class LoggingServiceTraceListener : System.Diagnostics.TraceListener
	{
		public override void Write(string message) { }

		public override void WriteLine(string message) => LoggingService.Info(message);

		public override void TraceEvent(System.Diagnostics.TraceEventCache eventCache, string source, System.Diagnostics.TraceEventType eventType, int id, string message)
		{
			string text = "[" + source + "] " + message;
			switch (eventType) {
				case System.Diagnostics.TraceEventType.Critical:
				case System.Diagnostics.TraceEventType.Error: LoggingService.Error(text); break;
				case System.Diagnostics.TraceEventType.Warning: LoggingService.Warn(text); break;
				case System.Diagnostics.TraceEventType.Information: LoggingService.Info(text); break;
				default: LoggingService.Debug(text); break;
			}
		}
	}
	}
}
