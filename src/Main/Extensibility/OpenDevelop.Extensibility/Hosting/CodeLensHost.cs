using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Hosting
{
	using OpenDevelop.Extensibility.Editor;

	/// <summary>A code element the IDE asks a CodeLens provider about: its kind name, description, identifier, range, project and tag properties.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CodeLensElement(string Kind, string Description, string UniqueIdentifier, TextRange Range, Guid? ProjectGuid = null,
		Dictionary<string, string>? Properties = null);

	/// <summary>A lens a provider gave the element at <paramref name="ElementIndex"/> of the request.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CodeLensResult(int ElementIndex, int LensId, string Text, string? Tooltip, bool Invokable, string? Image = null);

	/// <summary>
	/// Keeps the CodeLenses one <see cref="ICodeLensProvider"/> instance gave, per document, for the IDE (in process or in the
	/// extension's process): asking again for a document disposes its previous lenses, a click runs a lens by its id, and a
	/// lens's <see cref="CodeLens.Invalidate"/> calls <paramref name="invalidated"/>.
	/// </summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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
