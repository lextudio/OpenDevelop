using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>A range of a document: <see cref="Start"/> offset and <see cref="Length"/> in UTF-16 code units.</summary>
	public readonly record struct TextRange(int Start, int Length)
	{
		public int End => Start + Length;
	}

	/// <summary>An immutable copy of a document's text at one moment. Edits are made against a snapshot.</summary>
	public sealed class TextDocumentSnapshot
	{
		public TextDocumentSnapshot(string filePath, string text)
		{
			FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
			Text = text ?? throw new ArgumentNullException(nameof(text));
		}

		public string FilePath { get; }
		public string Text { get; }
		public int Length => Text.Length;
	}

	/// <summary>An immutable copy of an editor's state: its document, selection and caret.</summary>
	public sealed class TextViewSnapshot
	{
		public TextViewSnapshot(TextDocumentSnapshot document, TextRange selection, int caretOffset)
		{
			Document = document ?? throw new ArgumentNullException(nameof(document));
			if (selection.Start < 0 || selection.Length < 0 || selection.End > document.Length)
				throw new ArgumentOutOfRangeException(nameof(selection));
			if (caretOffset < 0 || caretOffset > document.Length)
				throw new ArgumentOutOfRangeException(nameof(caretOffset));
			Selection = selection;
			CaretOffset = caretOffset;
		}

		public TextDocumentSnapshot Document { get; }
		public TextRange Selection { get; }
		public int CaretOffset { get; }
	}

	/// <summary>
	/// Thrown by <see cref="EditorExtensibility.EditAsync"/> when a document no longer has the text of the snapshot an
	/// edit was made against. No edit of the batch has been applied; take a new snapshot and try again.
	/// </summary>
	public sealed class DocumentChangedException : InvalidOperationException
	{
		public DocumentChangedException(string filePath)
			: base("The document changed after the snapshot was taken: " + filePath)
		{
			FilePath = filePath;
		}

		public string FilePath { get; }
	}

	/// <summary>Collects the edits of one <see cref="EditorExtensibility.EditAsync"/> call.</summary>
	public sealed class EditBatch
	{
		readonly List<DocumentEdit> edits = new();

		internal EditBatch()
		{
		}

		internal IReadOnlyList<DocumentEdit> Edits => edits;

		/// <summary>Replaces <paramref name="range"/> of the snapshot's text with <paramref name="newText"/>.</summary>
		public EditBatch Replace(TextDocumentSnapshot document, TextRange range, string newText)
		{
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			if (newText == null)
				throw new ArgumentNullException(nameof(newText));
			if (range.Start < 0 || range.Length < 0 || range.End > document.Length)
				throw new ArgumentOutOfRangeException(nameof(range), range, "The range is outside the snapshot.");
			if (edits.Count > 0 && edits.Any(e => e.Document.FilePath == document.FilePath && !ReferenceEquals(e.Document, document)))
				throw new ArgumentException("All edits of one document in a batch must use the same snapshot.", nameof(document));
			edits.Add(new DocumentEdit(document, range, newText));
			return this;
		}

		public EditBatch Insert(TextDocumentSnapshot document, int offset, string text) => Replace(document, new TextRange(offset, 0), text);

		public EditBatch Delete(TextDocumentSnapshot document, TextRange range) => Replace(document, range, string.Empty);
	}

	/// <summary>
	/// A change of a text view's text: the file, and a snapshot taken after the change (null when the file is no longer
	/// open in a text editor). A burst of edits (typing, one batch) is reported once; the snapshot may include later edits.
	/// </summary>
	public sealed record TextViewChangedArgs(string FilePath, TextViewSnapshot? After);

	/// <summary>
	/// Receives text changes of open text views, after VisualStudio.Extensibility's ITextViewChangedListener. Calls arrive
	/// on a background thread, one at a time per subscription, in the order the IDE reported the changes.
	/// </summary>
	public interface ITextViewChangedListener
	{
		Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken);
	}

	internal sealed class TextViewChangedSubscription : OrderedEventSubscription<string>
	{
		readonly Hosting.IExtensibilityHost host;
		readonly ITextViewChangedListener listener;
		readonly Regex? filter;

		internal TextViewChangedSubscription(Hosting.IExtensibilityHost host, ITextViewChangedListener listener, string? filterRegex)
			: base(host)
		{
			this.host = host;
			this.listener = listener;
			filter = filterRegex == null ? null : new Regex(filterRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}

		/// <summary>Called by the host, on any thread, for each changed file; returns at once.</summary>
		internal void Post(string filePath)
		{
			if (filePath != null && (filter == null || filter.IsMatch(filePath)))
				Enqueue(filePath);
		}

		// The snapshot is taken when the change is delivered, so only paths cross the process for every burst of edits.
		protected override async Task DeliverAsync(string filePath, CancellationToken cancellationToken)
		{
			TextViewSnapshot? after = await host.GetTextViewAsync(filePath, cancellationToken).ConfigureAwait(false);
			await listener.TextViewChangedAsync(new TextViewChangedArgs(filePath, after), cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// The editor area: snapshots of text views and batches of edits. A batch is applied atomically, as one undo step
	/// per document, and only if every document still has its snapshot's text.
	/// </summary>
	public sealed class EditorExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal EditorExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// A snapshot of the text editor of the document that was active when the command was invoked, or null when
		/// that document is not open in a text editor.
		/// </summary>
		public async Task<TextViewSnapshot?> GetActiveTextViewAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (context == null)
				throw new ArgumentNullException(nameof(context));
			string? path = await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
			if (path == null)
				return null;
			return await extensibility.Host.GetTextViewAsync(path, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Subscribes <paramref name="listener"/> to text changes of open text views whose full path matches
		/// <paramref name="filterRegex"/> (case-insensitive; null for every file). Dispose the result to stop.
		/// </summary>
		public async Task<IDisposable> SubscribeAsync(ITextViewChangedListener listener, string? filterRegex, CancellationToken cancellationToken)
		{
			if (listener == null)
				throw new ArgumentNullException(nameof(listener));
			cancellationToken.ThrowIfCancellationRequested();
			var subscription = new TextViewChangedSubscription(extensibility.Host, listener, filterRegex);
			subscription.Attach(await extensibility.Host.SubscribeTextChangesAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			return subscription;
		}

		/// <summary>
		/// Applies the edits <paramref name="buildBatch"/> adds. Edits of one document must not overlap; offsets refer to
		/// the snapshot, so edits need no adjusting for each other.
		/// </summary>
		/// <exception cref="DocumentChangedException">A document changed after its snapshot; nothing was applied.</exception>
		public Task EditAsync(Action<EditBatch> buildBatch, CancellationToken cancellationToken)
		{
			if (buildBatch == null)
				throw new ArgumentNullException(nameof(buildBatch));
			cancellationToken.ThrowIfCancellationRequested();
			var batch = new EditBatch();
			buildBatch(batch);
			var edits = batch.Edits;
			if (edits.Count == 0)
				return Task.CompletedTask;
			foreach (var group in edits.GroupBy(e => e.Document.FilePath)) {
				var ordered = group.OrderBy(e => e.Range.Start).ThenBy(e => e.Range.Length).ToArray();
				for (int i = 1; i < ordered.Length; i++) {
					var previous = ordered[i - 1].Range;
					var current = ordered[i].Range;
					// Two insertions at one offset are ambiguous; a range may not start inside the previous one.
					if (current.Start < previous.End || (current.Start == previous.Start && current.Length == 0 && previous.Length == 0))
						throw new ArgumentException($"Edits of {group.Key} overlap: {previous} and {current}.", nameof(buildBatch));
				}
			}
			return extensibility.Host.ApplyEditsAsync(edits, cancellationToken);
		}
	}

	/// <summary>Describes a <see cref="TextViewExtension"/>; read at build time from an uninitialized instance.</summary>
	public sealed class TextViewExtensionConfiguration
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="extensions">The file name extensions, with their dot, of the documents it attaches to; none for every document.</param>
		public TextViewExtensionConfiguration(params string[] extensions)
		{
			if (extensions == null || extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A text view extension's file name extensions start with a dot, such as \".cs\".", nameof(extensions));
			Extensions = extensions.ToArray();
		}

		public IReadOnlyList<string> Extensions { get; }

		/// <summary>
		/// More documents it attaches to, as VisualStudio.Extensibility's <c>AppliesTo</c>: a document matching any filter
		/// here, or any of <see cref="Extensions"/>. With neither, it attaches to every document.
		/// </summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();
	}

	/// <summary>
	/// Which documents a <see cref="TextViewExtensionConfiguration"/> applies to, as VisualStudio.Extensibility's
	/// <c>DocumentFilter</c>: the documents of a file type, or the files a glob pattern matches.
	/// </summary>
	public sealed class DocumentFilter
	{
		DocumentFilter(IReadOnlyList<string> extensions, string? fileNamePattern)
		{
			Extensions = extensions;
			FileNamePattern = fileNamePattern;
		}

		/// <summary>The file name extensions it matches, with their dot; empty for a glob pattern.</summary>
		public IReadOnlyList<string> Extensions { get; }

		/// <summary>For a glob pattern: the regular expression the file's full path (with '/' separators) must match, case-insensitive.</summary>
		public string? FileNamePattern { get; }

		/// <summary>
		/// The documents of a file type the extension declares (a [Contribution] <see cref="Documents.FileType"/>, VS's
		/// document type): its extensions.
		/// </summary>
		public static DocumentFilter FromDocumentType(Documents.FileType fileType) =>
			new DocumentFilter((fileType ?? throw new ArgumentNullException(nameof(fileType))).Extensions, null);

		/// <summary>
		/// The files a glob pattern matches: <c>*</c> is any part of a name, <c>?</c> one character and <c>**/</c> any folders,
		/// such as <c>**/*.Designer.cs</c> or <c>*.md</c>. The pattern matches the end of the file's full path, so
		/// <c>docs/*.md</c> is a <c>.md</c> file in any folder named <c>docs</c>; case is ignored.
		/// </summary>
		public static DocumentFilter FromGlobPattern(string glob)
		{
			if (string.IsNullOrWhiteSpace(glob))
				throw new ArgumentException("A glob pattern is required.", nameof(glob));
			return new DocumentFilter(Array.Empty<string>(), GlobToRegex(glob.Replace('\\', '/')));
		}

		static string GlobToRegex(string glob)
		{
			var pattern = new System.Text.StringBuilder(glob.StartsWith("/", StringComparison.Ordinal) ? "^" : "(^|/)");
			for (int i = 0; i < glob.Length; i++) {
				char c = glob[i];
				if (string.CompareOrdinal(glob, i, "**/", 0, 3) == 0) {
					pattern.Append("(.*/)?");
					i += 2;
				} else if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*') {
					pattern.Append(".*");
					i++;
				} else if (c == '*') {
					pattern.Append("[^/]*");
				} else if (c == '?') {
					pattern.Append("[^/]");
				} else {
					pattern.Append(Regex.Escape(c.ToString()));
				}
			}
			return pattern.Append('$').ToString();
		}
	}

	/// <summary>
	/// Attached to each text editor the IDE opens (on the documents <see cref="TextViewExtensionConfiguration"/> names), and
	/// detached when it closes or its file is renamed ([Contribution]). Only for an extension with
	/// <see cref="OpenDevelop.Extensibility.ExtensionConfiguration.RequiresInProcessHosting"/>: the IDE creates one instance per editor with the
	/// public parameterless constructor, and hands it the editor as an <see cref="IServiceProvider"/> whose services are the
	/// IDE's own editor objects (in OpenDevelop, <c>ITextEditor</c> and AvalonEdit's <c>TextArea</c>).
	/// </summary>
	public abstract class TextViewExtension
	{
		/// <summary>Which documents it attaches to; by default every document.</summary>
		public virtual TextViewExtensionConfiguration TextViewExtensionConfiguration => new();

		/// <summary>Called on the UI thread when the editor opens.</summary>
		public abstract void Attach(IServiceProvider textView);

		/// <summary>Called on the UI thread when the editor closes or is reattached for a new file name.</summary>
		public abstract void Detach();
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Editor;

	public static class EditorExtensibilityExtensions
	{
		/// <summary>The editor area of the IDE API.</summary>
		public static EditorExtensibility Editor(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new EditorExtensibility(extensibility);
		}
	}
}
