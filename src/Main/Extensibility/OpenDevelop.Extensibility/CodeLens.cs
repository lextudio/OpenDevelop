using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>
	/// The kind of a code element a CodeLens is shown on, as VisualStudio.Extensibility's <c>CodeElementKind</c>: a name such
	/// as <c>Type</c>, compared case-sensitively.
	/// </summary>
	public readonly struct CodeElementKind : IEquatable<CodeElementKind>
	{
		CodeElementKind(string name)
		{
			this.name = name;
		}

		readonly string? name;

		public string Name => name ?? string.Empty;

		/// <summary>The kinds OpenDevelop's language services report.</summary>
		public static class KnownValues
		{
			public static CodeElementKind File { get; } = new("File");
			public static CodeElementKind Namespace { get; } = new("Namespace");
			public static CodeElementKind Type { get; } = new("Type");
			public static CodeElementKind Method { get; } = new("Method");
			public static CodeElementKind Constructor { get; } = new("Constructor");
			public static CodeElementKind Property { get; } = new("Property");
			public static CodeElementKind Indexer { get; } = new("Indexer");
			public static CodeElementKind Event { get; } = new("Event");
			public static CodeElementKind Field { get; } = new("Field");
			public static CodeElementKind Test { get; } = new("Test");
			public static CodeElementKind Other { get; } = new("Other");
		}

		/// <summary>A kind of the extension's own.</summary>
		public static CodeElementKind Custom(string name) =>
			new CodeElementKind(string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A kind name is required.", nameof(name)) : name);

		/// <summary>
		/// True when this kind is <paramref name="kind"/> or one of its sub-kinds (a name that continues it after a dot, as
		/// <c>Type.Class</c> is a <c>Type</c>).
		/// </summary>
		public bool IsOfKind(CodeElementKind kind)
		{
			return Name == kind.Name || Name.StartsWith(kind.Name + ".", StringComparison.Ordinal);
		}

		public static implicit operator CodeElementKind(string name) => Custom(name);

		public bool Equals(CodeElementKind other) => other.Name == Name;

		public override bool Equals(object? obj) => obj is CodeElementKind other && Equals(other);

		public static bool operator ==(CodeElementKind left, CodeElementKind right) => left.Equals(right);

		public static bool operator !=(CodeElementKind left, CodeElementKind right) => !left.Equals(right);

		public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

		public override string ToString() => Name;
	}

	/// <summary>A code element a CodeLens can be shown on, as VisualStudio.Extensibility's <c>CodeElement</c>.</summary>
	public readonly struct CodeElement
	{
		public CodeElement(CodeElementKind kind, string description, string uniqueIdentifier)
		{
			Kind = kind;
			this.description = description ?? string.Empty;
			this.uniqueIdentifier = uniqueIdentifier ?? throw new ArgumentNullException(nameof(uniqueIdentifier));
			ProjectGuid = null;
		}

		public CodeElementKind Kind { get; }

		/// <summary>The element's display name, such as a method's name.</summary>
		public string Description => description ?? string.Empty;

		/// <summary>Identifies the element (its symbol, when the language service knows one) within the document.</summary>
		public string UniqueIdentifier => uniqueIdentifier ?? string.Empty;

		/// <summary>The project the document belongs to, or null when it belongs to none.</summary>
		public Guid? ProjectGuid { get; init; }

		readonly string? description;
		readonly string? uniqueIdentifier;
	}

	/// <summary>
	/// A code element an extension's tagger reports (VS's CodeLensTag), so CodeLens providers show lenses on it as they do
	/// on the language service's elements. A tagger returns it inside a <see cref="TextMarkerTag"/> whose range is where the
	/// element starts.
	/// </summary>
	public readonly struct CodeLensTag : ITag
	{
		public CodeLensTag(CodeElementKind kind)
		{
			Kind = kind;
			properties = new Dictionary<string, string>();
		}

		public CodeLensTag(CodeElement codeElement)
		{
			Kind = codeElement.Kind;
			properties = new Dictionary<string, string>();
			Description = codeElement.Description;
			UniqueIdentifier = codeElement.UniqueIdentifier;
		}

		public CodeElementKind Kind { get; }

		/// <summary>The element's display name.</summary>
		public string Description { get => description ?? string.Empty; init => description = value; }

		/// <summary>Identifies the element within the document; a tag without one is identified by its position.</summary>
		public string UniqueIdentifier { get => uniqueIdentifier ?? string.Empty; init => uniqueIdentifier = value; }

		/// <summary>Extra values for the CodeLens providers: their <see cref="CodeElementContext.Properties"/>.</summary>
		public Dictionary<string, string> Properties { get => properties ?? new Dictionary<string, string>(); init => properties = value; }

		/// <summary>VS shows a placeholder before the lenses are created; OpenDevelop always shows the lenses when they come.</summary>
		public bool DisplayBeforeCreatingCodeLenses { get; init; }

		/// <summary>The project of the element, which the CodeLens providers see as <see cref="CodeElement.ProjectGuid"/>; empty for the document's own project.</summary>
		public Guid ProjectGuid { get; init; }

		readonly string? description;
		readonly string? uniqueIdentifier;
		readonly Dictionary<string, string>? properties;
	}

	/// <summary>Where a code element is, as VisualStudio.Extensibility's <c>CodeElementContext</c>.</summary>
	public readonly struct CodeElementContext
	{
		public CodeElementContext(TextDocumentSnapshot document, TextRange range)
		{
			Document = document ?? throw new ArgumentNullException(nameof(document));
			if (range.Start < 0 || range.Length < 0 || range.End > document.Length)
				throw new ArgumentOutOfRangeException(nameof(range));
			Range = range;
		}

		/// <summary>The document, as it was when the CodeLens was asked for.</summary>
		public TextDocumentSnapshot Document { get; }

		/// <summary>The element's range in <see cref="Document"/>.</summary>
		public TextRange Range { get; }

		/// <summary>More properties of the element: those of the tagger's <see cref="CodeLensTag"/>, if one reported it.</summary>
		public IReadOnlyDictionary<string, string> Properties { get => properties ?? EmptyProperties; init => properties = value; }

		readonly IReadOnlyDictionary<string, string>? properties;

		static readonly IReadOnlyDictionary<string, string> EmptyProperties = new Dictionary<string, string>();
	}

	/// <summary>The text a CodeLens shows, as VisualStudio.Extensibility's <c>CodeLensLabel</c>.</summary>
	public readonly struct CodeLensLabel
	{
		public CodeLensLabel()
		{
		}

		public string Text { get => text ?? string.Empty; init => text = value; }

		readonly string? text;

		public string? Tooltip { get; init; }

		/// <summary>The image shown before the text (VS's Image), for example <see cref="ImageMoniker.KnownValues"/>' FindSymbol; null for none.</summary>
		public ImageMoniker? Image { get; init; }
	}

	/// <summary>
	/// A CodeLens on one code element, as VisualStudio.Extensibility's <c>CodeLens</c>. The IDE disposes it when the element's
	/// lenses are asked for again (after an edit, say) or the document closes.
	/// </summary>
	public abstract class CodeLens : IDisposable
	{
		/// <summary>Raised by <see cref="Invalidate"/>.</summary>
		internal event Action? Invalidated;

		/// <summary>The label to show for <paramref name="codeElementContext"/>.</summary>
		public abstract Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken);

		/// <summary>Asks the IDE to ask for the labels again (when what the label shows has changed).</summary>
		public void Invalidate() => Invalidated?.Invoke();

		public void Dispose()
		{
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		protected virtual void Dispose(bool disposing)
		{
		}
	}

	/// <summary>A CodeLens the user can click, as VisualStudio.Extensibility's <c>InvokableCodeLens</c>.</summary>
	public abstract class InvokableCodeLens : CodeLens
	{
		/// <summary>
		/// Called on a background thread when the user clicks the lens; <paramref name="clientContext"/> has the lens's
		/// document as the active document and the selection.
		/// </summary>
		public abstract Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken);
	}

	/// <summary>
	/// A CodeLens that shows UI when the user clicks it, as VisualStudio.Extensibility's <c>VisualCodeLens</c>: the IDE
	/// shows the control in a dialog titled with the lens's label, and disposes it when the dialog closes.
	/// </summary>
	public abstract class VisualCodeLens : CodeLens
	{
		/// <summary>
		/// Called on a background thread when the user clicks the lens; returns the UI to show. <paramref name="clientContext"/>
		/// has the lens's document as the active document and the selection.
		/// </summary>
		public abstract Task<ToolWindows.RemoteUserControl> GetVisualizationAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken);
	}

	/// <summary>Describes an <see cref="ICodeLensProvider"/>, as VisualStudio.Extensibility's <c>CodeLensProviderConfiguration</c>.</summary>
	public sealed class CodeLensProviderConfiguration
	{
		public CodeLensProviderConfiguration(string displayName)
		{
			DisplayName = string.IsNullOrWhiteSpace(displayName) ? throw new ArgumentException("A display name is required.", nameof(displayName)) : displayName;
		}

		public string DisplayName { get; }

		/// <summary>Orders this provider's lenses among the others on an element: lower first.</summary>
		public int Priority { get; init; }
	}

	/// <summary>
	/// Gives code elements CodeLenses, as VisualStudio.Extensibility's <c>ICodeLensProvider</c>. Implement it on a
	/// [Contribution] <see cref="ExtensionPart"/>; implement <see cref="ITextViewExtensionConfigurationProvider"/> too to limit
	/// the documents it applies to. One instance serves every editor; it may run in the extension's own process.
	/// </summary>
	public interface ICodeLensProvider
	{
		/// <summary>Read at build time from an uninitialized instance: return a new object, using no fields.</summary>
		CodeLensProviderConfiguration CodeLensProviderConfiguration { get; }

		/// <summary>A lens for <paramref name="codeElement"/>, or null for none.</summary>
		Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken);
	}
}

namespace OpenDevelop.Extensibility.Hosting
{
	using OpenDevelop.Extensibility.Editor;

	/// <summary>A code element the IDE asks a CodeLens provider about: its kind name, description, identifier, range, project and tag properties.</summary>
	public sealed record CodeLensElement(string Kind, string Description, string UniqueIdentifier, TextRange Range, Guid? ProjectGuid = null,
		Dictionary<string, string>? Properties = null);

	/// <summary>A lens a provider gave the element at <paramref name="ElementIndex"/> of the request.</summary>
	public sealed record CodeLensResult(int ElementIndex, int LensId, string Text, string? Tooltip, bool Invokable, string? Image = null);

	/// <summary>
	/// Keeps the CodeLenses one <see cref="ICodeLensProvider"/> instance gave, per document, for the IDE (in process or in the
	/// extension's process): asking again for a document disposes its previous lenses, a click runs a lens by its id, and a
	/// lens's <see cref="CodeLens.Invalidate"/> calls <paramref name="invalidated"/>.
	/// </summary>
	public sealed class CodeLensHost : IDisposable
	{
		readonly ICodeLensProvider provider;
		readonly Action invalidated;
		readonly Func<ToolWindows.RemoteUserControl, string, CancellationToken, Task>? showVisualization;
		readonly object gate = new();
		readonly Dictionary<string, List<int>> lensIdsByDocument = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<int, (CodeLens Lens, CodeElementContext Context)> lenses = new();
		int nextId;

		/// <param name="showVisualization">
		/// Shows a <see cref="VisualCodeLens"/>'s control with a title and completes when it is closed; by default a dialog of
		/// the provider's own <c>Shell()</c> (a provider that is no <see cref="ExtensionPart"/> then has no visual lenses).
		/// </param>
		public CodeLensHost(ICodeLensProvider provider, Action invalidated, Func<ToolWindows.RemoteUserControl, string, CancellationToken, Task>? showVisualization = null)
		{
			this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
			this.invalidated = invalidated ?? throw new ArgumentNullException(nameof(invalidated));
			if (showVisualization == null && provider is ExtensionPart part)
				showVisualization = (control, title, ct) => part.Extensibility.Shell().ShowDialogAsync(control, title, Shell.DialogOption.Close, ct);
			this.showVisualization = showVisualization;
		}

		/// <summary>The lenses of <paramref name="elements"/> in the document; the document's previous lenses are disposed.</summary>
		public async Task<CodeLensResult[]> ProvideAsync(string filePath, string text, IReadOnlyList<CodeLensElement> elements, CancellationToken cancellationToken)
		{
			if (filePath == null)
				throw new ArgumentNullException(nameof(filePath));
			if (elements == null)
				throw new ArgumentNullException(nameof(elements));
			Release(filePath);
			var document = new TextDocumentSnapshot(filePath, text ?? throw new ArgumentNullException(nameof(text)));
			var results = new List<CodeLensResult>();
			var created = new List<int>();
			try {
				for (int i = 0; i < elements.Count; i++) {
					CodeLensElement element = elements[i];
					if (element == null || element.Range.Start < 0 || element.Range.Length < 0 || element.Range.End > document.Length)
						continue;
					var context = new CodeElementContext(document, element.Range) { Properties = element.Properties ?? new Dictionary<string, string>() };
					var codeElement = new CodeElement(CodeElementKind.Custom(element.Kind), element.Description, element.UniqueIdentifier) { ProjectGuid = element.ProjectGuid };
					CodeLens? lens = await provider.TryCreateCodeLensAsync(codeElement, context, cancellationToken).ConfigureAwait(false);
					if (lens == null)
						continue;
					int id;
					lock (gate) {
						id = ++nextId;
						lenses[id] = (lens, context);
					}
					created.Add(id);
					lens.Invalidated += invalidated;
					CodeLensLabel label = await lens.GetLabelAsync(context, cancellationToken).ConfigureAwait(false);
					results.Add(new CodeLensResult(i, id, label.Text ?? string.Empty, label.Tooltip, lens is InvokableCodeLens || lens is VisualCodeLens && showVisualization != null,
						label.Image is { Name.Length: > 0 } image ? image.Name : null));
				}
			} catch {
				DisposeLenses(created);
				throw;
			}
			lock (gate) {
				// A concurrent request for the same document keeps only the newest lenses.
				if (lensIdsByDocument.Remove(filePath, out List<int>? superseded))
					DisposeLensesLocked(superseded);
				lensIdsByDocument[filePath] = created;
			}
			return results.ToArray();
		}

		/// <summary>Runs the invokable lens <paramref name="lensId"/>, or shows a visual one; false when it is gone or cannot be invoked.</summary>
		public async Task<bool> ExecuteAsync(int lensId, CancellationToken cancellationToken)
		{
			(CodeLens Lens, CodeElementContext Context) entry;
			lock (gate) {
				if (!lenses.TryGetValue(lensId, out entry))
					return false;
			}
			// A lens is clicked in its document's editor, which is the active document.
			string path = entry.Context.Document.FilePath;
			var clientContext = new ClientContext(path, path, (provider as ExtensionPart)?.TryGetExtensibility());
			if (entry.Lens is VisualCodeLens visual && showVisualization != null) {
				CodeLensLabel label = await visual.GetLabelAsync(entry.Context, cancellationToken).ConfigureAwait(false);
				ToolWindows.RemoteUserControl control = await visual.GetVisualizationAsync(entry.Context, clientContext, cancellationToken).ConfigureAwait(false)
					?? throw new InvalidOperationException(visual.GetType().FullName + ".GetVisualizationAsync returned null.");
				using (control)
					await showVisualization(control, label.Text ?? string.Empty, cancellationToken).ConfigureAwait(false);
				return true;
			}
			if (entry.Lens is not InvokableCodeLens invokable)
				return false;
			await invokable.ExecuteAsync(entry.Context, clientContext, cancellationToken).ConfigureAwait(false);
			return true;
		}

		/// <summary>Disposes the document's lenses (it closed).</summary>
		public void Release(string filePath)
		{
			lock (gate) {
				if (lensIdsByDocument.Remove(filePath, out List<int>? ids))
					DisposeLensesLocked(ids);
			}
		}

		public void Dispose()
		{
			lock (gate) {
				DisposeLensesLocked(lenses.Keys.ToList());
				lensIdsByDocument.Clear();
			}
		}

		void DisposeLenses(List<int> ids)
		{
			lock (gate)
				DisposeLensesLocked(ids);
		}

		void DisposeLensesLocked(List<int> ids)
		{
			foreach (int id in ids) {
				if (!lenses.Remove(id, out var entry))
					continue;
				entry.Lens.Invalidated -= invalidated;
				try {
					entry.Lens.Dispose();
				} catch {
					// A lens's Dispose failing must not keep the others alive.
				}
			}
		}
	}
}
