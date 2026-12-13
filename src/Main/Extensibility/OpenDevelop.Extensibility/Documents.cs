using System.Diagnostics.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Documents
{
	/// <summary>
	/// How <see cref="DocumentsExtensibility.OpenDocumentAsync(string, OpenDocumentOptions, CancellationToken)"/> opens a
	/// document (VS's OpenDocumentOptions, with ranges as offsets). <see cref="Selection"/> is selected in a text editor;
	/// <see cref="EnsureVisible"/> (the selection when null) is scrolled into view; <see cref="Activate"/> null means
	/// activate. A range past the end of the text is clipped to it.
	/// </summary>
	public sealed record OpenDocumentOptions(Editor.TextRange? Selection = null, Editor.TextRange? EnsureVisible = null, bool? Activate = null);

	/// <summary>What closing a document does with its unsaved changes (VS's SaveDocumentOption).</summary>
	public enum SaveDocumentOption
	{
		/// <summary>Unsaved changes are discarded.</summary>
		NoSave = 0,
		/// <summary>Unsaved changes are saved without asking.</summary>
		SaveIfDirty = 1,
		/// <summary>The user is asked whether to save unsaved changes, and may keep the document open.</summary>
		PromptSave = 2,
	}

	/// <summary>
	/// The documents area: open documents and read their text. Documents are named by their full path; text is
	/// returned as a snapshot (a string), never as a live buffer.
	/// </summary>
	public sealed class DocumentsExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal DocumentsExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>Opens the file in its default editor and makes it the active document.</summary>
		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			CheckPath(path);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.OpenDocumentAsync(path, cancellationToken);
		}

		/// <summary>
		/// A snapshot of the document's text: the editor's current text when the file is open (including unsaved
		/// changes), otherwise the file on disk.
		/// </summary>
		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken)
		{
			CheckPath(path);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetDocumentTextAsync(path, cancellationToken);
		}

		/// <summary>
		/// Opens the file in its default editor as <paramref name="options"/> says: a text selection, a range scrolled
		/// into view, and whether the document becomes active.
		/// </summary>
		public Task OpenDocumentAsync(string path, OpenDocumentOptions options, CancellationToken cancellationToken)
		{
			CheckPath(path);
			if (options == null)
				throw new ArgumentNullException(nameof(options));
			CheckRange(options.Selection, nameof(options.Selection));
			CheckRange(options.EnsureVisible, nameof(options.EnsureVisible));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.OpenDocumentAsync(path, options, cancellationToken);
		}

		static void CheckRange(Editor.TextRange? range, string name)
		{
			if (range is { } r && (r.Start < 0 || r.Length < 0))
				throw new ArgumentOutOfRangeException(name, "A range needs a non-negative start and length.");
		}

		/// <summary>Saves the file if it is open in the IDE; a file that is not open is left alone.</summary>
		public Task SaveDocumentAsync(string path, CancellationToken cancellationToken)
		{
			CheckPath(path);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SaveDocumentAsync(path, cancellationToken);
		}

		/// <summary>
		/// Reloads the file from disk if it is open in the IDE, dropping its unsaved changes (VS's <c>ITextDocumentEditor.Reload</c>);
		/// a file that is not open is left alone.
		/// </summary>
		public Task ReloadDocumentAsync(string path, CancellationToken cancellationToken)
		{
			CheckPath(path);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ReloadDocumentAsync(path, cancellationToken);
		}

		/// <summary>
		/// Saves the file open in the IDE under <paramref name="newPath"/> (VS's <c>ITextDocumentEditor.SaveAs</c>); the
		/// document is then that file. False when the file is not open or could not be saved.
		/// </summary>
		public Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			CheckPath(path);
			CheckPath(newPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SaveDocumentAsAsync(path, newPath, cancellationToken);
		}

		/// <summary>
		/// Writes the content of the file open in the IDE, unsaved changes included, to <paramref name="newPath"/>
		/// (VS's <c>ITextDocumentEditor.SaveCopy</c>); the document keeps its path and dirty state. False when the
		/// file is not open or could not be saved.
		/// </summary>
		public Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			CheckPath(path);
			CheckPath(newPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SaveDocumentCopyAsync(path, newPath, cancellationToken);
		}

		/// <summary>
		/// Renames the file on disk to <paramref name="newPath"/>, as the IDE renames files (projects and open documents
		/// follow; VS's <c>ITextDocumentEditor.Rename</c>). False when it was not renamed.
		/// </summary>
		public Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			CheckPath(path);
			CheckPath(newPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RenameDocumentAsync(path, newPath, cancellationToken);
		}

		/// <summary>Saves every open file with unsaved changes.</summary>
		public Task SaveAllAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SaveAllDocumentsAsync(cancellationToken);
		}

		/// <summary>
		/// Closes every view of the file; <paramref name="saveOption"/> says what happens to unsaved changes. True when
		/// the file is no longer open (also when it was not open), false when the user kept it open from the save prompt.
		/// </summary>
		public Task<bool> CloseDocumentAsync(string path, SaveDocumentOption saveOption, CancellationToken cancellationToken)
		{
			CheckPath(path);
			if (!Enum.IsDefined(saveOption))
				throw new ArgumentOutOfRangeException(nameof(saveOption));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.CloseDocumentAsync(path, saveOption, cancellationToken);
		}

		/// <summary>The full paths of the files open in the IDE, untitled documents excluded.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<IReadOnlyList<string>> GetOpenDocumentPathsAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetOpenDocumentsAsync(cancellationToken);
		}

		/// <summary>
		/// A snapshot of the open document at <paramref name="path"/> (its text as the editor holds it, unsaved changes
		/// included), or null when the file is not open. Mirrors VisualStudio.Extensibility's GetOpenDocumentAsync.
		/// </summary>
		public Task<Editor.TextDocumentSnapshot?> GetOpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			CheckPath(path);
			cancellationToken.ThrowIfCancellationRequested();
			return GetOpenAsync(path, cancellationToken);
		}

		/// <summary>The open document a <c>file:</c> URI names, or null; see <see cref="GetOpenDocumentAsync(string, CancellationToken)"/>.</summary>
		public Task<Editor.TextDocumentSnapshot?> GetOpenDocumentAsync(Uri documentUri, CancellationToken cancellationToken)
		{
			return GetOpenDocumentAsync(WorkspacePath(documentUri), cancellationToken);
		}

		/// <summary>Opens the file a <c>file:</c> URI names; see <see cref="OpenDocumentAsync(string, CancellationToken)"/>.</summary>
		public Task OpenDocumentAsync(Uri documentUri, CancellationToken cancellationToken)
			=> OpenDocumentAsync(WorkspacePath(documentUri), cancellationToken);

		/// <summary>Opens the file a <c>file:</c> URI names; see <see cref="OpenDocumentAsync(string, OpenDocumentOptions, CancellationToken)"/>.</summary>
		public Task OpenDocumentAsync(Uri documentUri, OpenDocumentOptions options, CancellationToken cancellationToken)
			=> OpenDocumentAsync(WorkspacePath(documentUri), options, cancellationToken);

		/// <summary>Saves the file a <c>file:</c> URI names; see <see cref="SaveDocumentAsync(string, CancellationToken)"/>.</summary>
		public Task SaveDocumentAsync(Uri documentUri, CancellationToken cancellationToken)
			=> SaveDocumentAsync(WorkspacePath(documentUri), cancellationToken);

		/// <summary>Closes the file a <c>file:</c> URI names; see <see cref="CloseDocumentAsync(string, SaveDocumentOption, CancellationToken)"/>.</summary>
		public Task<bool> CloseDocumentAsync(Uri documentUri, SaveDocumentOption saveOption, CancellationToken cancellationToken)
			=> CloseDocumentAsync(WorkspacePath(documentUri), saveOption, cancellationToken);

		/// <summary>The workspace path a <c>file:</c> URI names. Other schemes are refused until remote workspaces exist.</summary>
		static string WorkspacePath(Uri documentUri)
		{
			ArgumentNullException.ThrowIfNull(documentUri);
			if (!documentUri.IsAbsoluteUri || !documentUri.IsFile)
				throw new ArgumentException("A file URI is required: " + documentUri, nameof(documentUri));
			return documentUri.LocalPath;
		}

		async Task<Editor.TextDocumentSnapshot?> GetOpenAsync(string path, CancellationToken cancellationToken)
		{
			IReadOnlyList<string> open = await extensibility.Host.GetOpenDocumentsAsync(cancellationToken).ConfigureAwait(false);
			string? match = null;
			foreach (string candidate in open)
				if (Workspaces.WorkspacesExtensibility.SamePath(candidate, path))
					match = candidate;
			if (match == null)
				return null;
			return new Editor.TextDocumentSnapshot(match, await extensibility.Host.GetDocumentTextAsync(match, cancellationToken).ConfigureAwait(false));
		}

		/// <summary>
		/// Subscribes <paramref name="listener"/> to document events (opened, closed, saved) of files whose full path
		/// matches <paramref name="filterRegex"/> (case-insensitive; null for every file). Dispose the result to stop.
		/// </summary>
		public async Task<IDisposable> SubscribeAsync(IDocumentEventsListener listener, string? filterRegex, CancellationToken cancellationToken)
		{
			if (listener == null)
				throw new ArgumentNullException(nameof(listener));
			cancellationToken.ThrowIfCancellationRequested();
			var subscription = new DocumentEventsSubscription(extensibility.Host, listener, filterRegex);
			subscription.Attach(await extensibility.Host.SubscribeDocumentEventsAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			return subscription;
		}

		static void CheckPath(string path)
		{
			if (path == null)
				throw new ArgumentNullException(nameof(path));
			if (!System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("A full path is required: " + path, nameof(path));
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Documents;

	public static class DocumentsExtensibilityExtensions
	{
		/// <summary>The documents area of the IDE API.</summary>
		public static DocumentsExtensibility Documents(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new DocumentsExtensibility(extensibility);
		}
	}
}
