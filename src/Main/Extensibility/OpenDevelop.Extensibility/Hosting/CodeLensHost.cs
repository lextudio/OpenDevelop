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
	public sealed record CodeLensResult(int ElementIndex, int LensId, string Text, string? Tooltip, bool Invokable, string? Image = null, CodeLensMenuItem[]? Menu = null);

	/// <summary>
	/// An item of a <see cref="MenuCodeLens"/>'s menu; the IDE runs item <c>i</c> by index <c>i</c>, and its alternate (when it
	/// has one) by index <c>menu length + i</c>. A separator has no title and runs nothing.
	/// </summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CodeLensMenuItem(string Title, string? Icon = null, string? Detail = null, string? Tooltip = null, bool IsSeparator = false,
		string? AlternateTitle = null, string? AlternateIcon = null);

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
		readonly Dictionary<int, Entry> lenses = new();
		int nextId;
		// The last document asked about. Resolving lenses one at a time sends the same text again for each, and a
		// snapshot builds its line table on first use; equal text reuses the snapshot and its table.
		TextDocumentSnapshot? lastDocument;

		// Menu: the items as sent, a null standing for a separator.
		sealed record Entry(CodeLens Lens, CodeElementContext Context, string UniqueIdentifier, IReadOnlyList<DynamicMenuCommand?> Menu);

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
		/// <param name="keepOthers">
		/// True when only some elements of the document are asked for (those that came into view): the lenses the other elements
		/// got for the same text stay usable.
		/// </param>
		public async Task<CodeLensResult[]> ProvideAsync(string filePath, string text, IReadOnlyList<CodeLensElement> elements, CancellationToken cancellationToken, bool keepOthers = false)
		{
			if (filePath == null)
				throw new ArgumentNullException(nameof(filePath));
			if (elements == null)
				throw new ArgumentNullException(nameof(elements));
			if (text == null)
				throw new ArgumentNullException(nameof(text));
			// Read before Release, which forgets the file's snapshot.
			TextDocumentSnapshot? last = Volatile.Read(ref lastDocument);
			if (!keepOthers)
				Release(filePath);
			var document = last != null && string.Equals(last.FilePath, filePath, StringComparison.Ordinal) && string.Equals(last.Text, text, StringComparison.Ordinal)
				? last
				: new TextDocumentSnapshot(filePath, text);
			Volatile.Write(ref lastDocument, document);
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
						lenses[id] = new Entry(lens, context, element.UniqueIdentifier, Array.Empty<DynamicMenuCommand?>());
					}
					created.Add(id);
					lens.Invalidated += invalidated;
					CodeLensLabel label = await lens.GetLabelAsync(context, cancellationToken).ConfigureAwait(false);
					CodeLensMenuItem[]? menu = null;
					if (lens is MenuCodeLens menuLens) {
						var items = MenuOf(await menuLens.GetMenuItemsAsync(context, cancellationToken).ConfigureAwait(false));
						lock (gate) {
							if (lenses.TryGetValue(id, out Entry? entry))
								lenses[id] = entry with { Menu = items };
						}
						if (items.Any(item => item != null))
							menu = items.Select(item => item == null ? new CodeLensMenuItem(string.Empty, IsSeparator: true)
								: new CodeLensMenuItem(item.DisplayName, NameOf(item.Icon), item.DetailText, item.TooltipText, false,
									item.Alternate is { IsEnabled: true } alternate ? alternate.DisplayName : null,
									item.Alternate is { IsEnabled: true } ? NameOf(item.Alternate.Icon) : null)).ToArray();
					}
					results.Add(new CodeLensResult(i, id, label.Text ?? string.Empty, label.Tooltip, lens is InvokableCodeLens || lens is VisualCodeLens && showVisualization != null,
						NameOf(label.Image), menu));
				}
			} catch {
				DisposeLenses(created);
				throw;
			}
			lock (gate) {
				// A concurrent request for the same document keeps only the newest lenses.
				if (lensIdsByDocument.Remove(filePath, out List<int>? previous)) {
					List<int> superseded = keepOthers ? previous.Where(id => IsSupersededLocked(id, elements, document)).ToList() : previous;
					DisposeLensesLocked(superseded);
					if (keepOthers)
						created.InsertRange(0, previous.Except(superseded));
				}
				lensIdsByDocument[filePath] = created;
			}
			return results.ToArray();
		}

		// A lens of another text of the document, or one of an element that was asked for again.
		bool IsSupersededLocked(int id, IReadOnlyList<CodeLensElement> elements, TextDocumentSnapshot document)
			=> !lenses.TryGetValue(id, out Entry? entry)
				|| entry.Context.Document.Text != document.Text
				|| elements.Any(e => e != null && e.UniqueIdentifier == entry.UniqueIdentifier && e.Range.Start == entry.Context.Range.Start);

		static string? NameOf(ImageMoniker? image) => image is { Name.Length: > 0 } named ? named.Name : null;

		/// <summary>
		/// The enabled commands and the separators of a lens menu, a null for a separator; separators at either end or next to
		/// another are dropped.
		/// </summary>
		static DynamicMenuCommand?[] MenuOf(IReadOnlyList<DynamicMenuItem>? items)
		{
			var menu = new List<DynamicMenuCommand?>();
			foreach (DynamicMenuItem? item in items ?? Array.Empty<DynamicMenuItem>()) {
				if (item is DynamicMenuCommand { IsEnabled: true } command)
					menu.Add(command);
				else if (item is DynamicMenuSeparator && menu.Count > 0 && menu[^1] != null)
					menu.Add(null);
			}
			if (menu.Count > 0 && menu[^1] == null)
				menu.RemoveAt(menu.Count - 1);
			return menu.ToArray();
		}

		/// <summary>Runs the invokable lens <paramref name="lensId"/>, or shows a visual one; false when it is gone or cannot be invoked.</summary>
		/// <param name="menuItem">For a <see cref="MenuCodeLens"/>, the index of the menu item to run.</param>
		public async Task<bool> ExecuteAsync(int lensId, CancellationToken cancellationToken, int menuItem = -1)
		{
			Entry? entry;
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
			if (entry.Lens is MenuCodeLens) {
				int count = entry.Menu.Count;
				DynamicMenuCommand? command = menuItem >= 0 && menuItem < count ? entry.Menu[menuItem]
					: menuItem >= count && menuItem < 2 * count ? entry.Menu[menuItem - count]?.Alternate : null;
				if (command is not { IsEnabled: true })
					return false;
				await command.Callback(clientContext, cancellationToken).ConfigureAwait(false);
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
			// A closed document's text is not kept for a request that may never come.
			if (Volatile.Read(ref lastDocument) is { } last && string.Equals(last.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
				Interlocked.CompareExchange(ref lastDocument, null, last);
		}

		public void Dispose()
		{
			lock (gate) {
				DisposeLensesLocked(lenses.Keys.ToList());
				lensIdsByDocument.Clear();
			}
			Volatile.Write(ref lastDocument, null);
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
