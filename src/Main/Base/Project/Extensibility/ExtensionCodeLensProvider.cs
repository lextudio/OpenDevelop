#nullable enable
#pragma warning disable OD0001 // IOpenLensProvider is obsolete for add-ins; the IDE itself shows its lenses through it.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's CodeLens provider (<see cref="ICodeLensProvider"/>) in one editor: while attached, an OpenLens provider
	/// for that editor's file, which asks the extension for a lens on each anchor the language services found (types and
	/// members) and shows its label; a click on an invokable lens runs it. A lens's Invalidate refreshes the provider's lenses.
	/// </summary>
	public sealed class ExtensionCodeLensProvider : ITextEditorExtension, IOpenLensProvider
	{
		/// <summary>The lenses of one request (its flag: keep the lenses of the elements not asked for); installed at startup next to the tagger factory.</summary>
		public static Func<Type, string, string, IReadOnlyList<CodeLensElement>, bool, CancellationToken, Task<IReadOnlyList<CodeLensResult>>>? ProvideFactory { get; set; }

		/// <summary>Runs a lens by its id, or an item of its menu by its index (-1 for none).</summary>
		public static Func<Type, int, int, CancellationToken, Task<bool>>? ExecuteFactory { get; set; }

		/// <summary>Disposes the provider's lenses of a closed document.</summary>
		public static Func<Type, string, Task>? ReleaseFactory { get; set; }

		/// <summary>The OpenLens provider id of an extension provider type.</summary>
		public static string ProviderIdOf(string providerType) => "extension:" + providerType;

		/// <summary>Asks every editor to show the lenses of <paramref name="providerType"/> again.</summary>
		public static void RequestRefresh(string providerType)
		{
			if (providerType != null)
				SD.GetService<OpenLensProviderRegistry>()?.RequestRefresh(new OpenLensRefreshEventArgs(ProviderIdOf(providerType)));
		}

		readonly int priority;
		readonly bool createWhenVisible;
		ITextEditor? editor;
		string? fileName;
		IDisposable? registration;

		/// <param name="createWhenVisible">Every element gets a placeholder; its lens is created when the element is shown.</param>
		public ExtensionCodeLensProvider(Type providerType, int priority = 0, bool createWhenVisible = false)
		{
			ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
			this.priority = priority;
			this.createWhenVisible = createWhenVisible;
		}

		public Type ProviderType { get; }

		public string Id => ProviderIdOf(ProviderType.FullName!);

		/// <summary>
		/// After the built-in lenses (references), ordered by the provider's priority; a negative priority puts the provider
		/// before them, at the start of the row (the test status button).
		/// </summary>
		public int Order => priority < 0 ? priority : 1000 + priority;

		public void Attach(ITextEditor editor)
		{
			this.editor = editor ?? throw new ArgumentNullException(nameof(editor));
			fileName = editor.FileName?.ToString();
			var registry = SD.GetService<OpenLensProviderRegistry>();
			if (registry == null || fileName == null)
				return;
			registration = registry.RegisterProvider(this);
			registry.RequestRefresh(new OpenLensRefreshEventArgs(Id));
		}

		public void Detach()
		{
			registration?.Dispose();
			registration = null;
			string? closed = fileName;
			editor = null;
			fileName = null;
			var release = ReleaseFactory;
			if (closed != null && release != null)
				_ = ReleaseQuietlyAsync(release, closed);
		}

		async Task ReleaseQuietlyAsync(Func<Type, string, Task> release, string closed)
		{
			try {
				await release(ProviderType, closed).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("CodeLens provider " + ProviderType.FullName + " failed to release " + closed + ": " + ex.Message);
			}
		}

		public bool CanHandle(OpenLensDocumentContext context)
			=> fileName != null && string.Equals(context.FileName, fileName, StringComparison.OrdinalIgnoreCase);

		public async Task<IReadOnlyList<OpenLensItem>> ProvideAsync(OpenLensDocumentContext context, IReadOnlyList<OpenLensAnchor> anchors, CancellationToken cancellationToken)
		{
			var factory = ProvideFactory;
			var current = editor;
			if (factory == null || current == null || anchors.Count == 0)
				return Array.Empty<OpenLensItem>();
			// An element that asks for a placeholder (VS's DisplayBeforeCreatingCodeLenses) shows one at once; its lens is
			// created when OpenLens resolves the placeholder.
			var placeholders = Placeholders(anchors);
			var now = anchors.Where(a => !WantsPlaceholder(a)).ToList();
			if (now.Count == 0)
				return placeholders;
			var items = await CreateAsync(factory, current, context, now, keepOthers: false, cancellationToken).ConfigureAwait(false);
			return placeholders.Count == 0 ? items : items.Concat(placeholders).ToList();
		}

		bool WantsPlaceholder(OpenLensAnchor anchor) => createWhenVisible || anchor.ShowPlaceholder;

		/// <summary>The placeholder items of the anchors that ask for one, each resolved by <see cref="ResolveAsync"/>.</summary>
		public IReadOnlyList<OpenLensItem> Placeholders(IReadOnlyList<OpenLensAnchor> anchors)
			=> anchors.Where(WantsPlaceholder)
				.Select(a => new OpenLensItem(Id, Id + ":pending:" + a.AnchorId, a.AnchorId, Order, new OpenLensPresentation(PlaceholderTitle), null, ResolveData: a, IsResolved: false))
				.ToList();

		/// <summary>The text a placeholder shows until its lens is created.</summary>
		public const string PlaceholderTitle = "...";

		async Task<IReadOnlyList<OpenLensItem>> CreateAsync(Func<Type, string, string, IReadOnlyList<CodeLensElement>, bool, CancellationToken, Task<IReadOnlyList<CodeLensResult>>> factory,
			ITextEditor current, OpenLensDocumentContext context, IReadOnlyList<OpenLensAnchor> anchors, bool keepOthers, CancellationToken cancellationToken)
		{
			// The document, which also turns the anchors' positions into offsets, belongs to the UI thread.
			var (text, elements) = await SD.MainThread.InvokeAsync(() => {
				string documentText = current.Document.Text;
				Guid? projectGuid = ProjectGuidOf(context.FileName);
				return (documentText, anchors.Select(anchor => ToElement(context, anchor, documentText.Length))
					.Select(element => element.ProjectGuid == null ? element with { ProjectGuid = projectGuid } : element).ToList());
			}).ConfigureAwait(false);
			IReadOnlyList<CodeLensResult> results;
			try {
				results = await factory(ProviderType, context.FileName, text, elements, keepOthers, cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				throw;
			} catch (Exception ex) {
				LoggingService.Warn("CodeLens provider " + ProviderType.FullName + " failed: " + ex.Message);
				return Array.Empty<OpenLensItem>();
			}
			return ToItems(results, anchors);
		}

		/// <summary>Turns the extension's lenses into OpenLens items on their anchors; results naming no anchor are dropped.</summary>
		public IReadOnlyList<OpenLensItem> ToItems(IReadOnlyList<CodeLensResult> results, IReadOnlyList<OpenLensAnchor> anchors)
		{
			var items = new List<OpenLensItem>();
			foreach (CodeLensResult result in results ?? Array.Empty<CodeLensResult>()) {
				if (result == null || result.ElementIndex < 0 || result.ElementIndex >= anchors.Count)
					continue;
				OpenLensCommand? command = null;
				int lensId = result.LensId;
				if (result.Menu is { Length: > 0 } menu) {
					// Item i runs by index i, its alternate by index menu.Length + i (CodeLensMenuItem).
					command = new OpenLensCommand("OpenLens.ShowMenu", new OpenLensMenu(menu
						.Select((item, index) => item.IsSeparator ? OpenLensMenuItem.Separator
							: new OpenLensMenuItem(item.Title, () => _ = ExecuteAsync(lensId, index), item.Icon) {
								Detail = item.Detail,
								Tooltip = item.Tooltip,
								Alternate = item.AlternateTitle == null ? null
									: new OpenLensMenuItem(item.AlternateTitle, () => _ = ExecuteAsync(lensId, menu.Length + index), item.AlternateIcon),
							}).ToList()));
				} else if (result.Invokable) {
					command = new OpenLensCommand("OpenLens.RunAction", (Action)(() => _ = ExecuteAsync(lensId)));
				}
				items.Add(new OpenLensItem(Id, Id + ":" + result.LensId, anchors[result.ElementIndex].AnchorId, Order,
					new OpenLensPresentation(result.Text ?? string.Empty, result.Tooltip, IconKey: result.Image), command, ResolveData: null, IsResolved: true));
			}
			return items;
		}

		/// <summary>Runs a clicked lens in the background; a failure is logged.</summary>
		internal async Task ExecuteAsync(int lensId, int menuItem = -1)
		{
			var execute = ExecuteFactory;
			if (execute == null)
				return;
			try {
				await Task.Run(() => execute(ProviderType, lensId, menuItem, CancellationToken.None)).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("CodeLens " + lensId + " of " + ProviderType.FullName + " failed: " + ex.Message);
			}
		}

		/// <summary>
		/// Creates the lens of a placeholder (keeping its lens id, so OpenLens replaces it in place); an item already
		/// resolved is returned as it is. A placeholder whose provider shows no lens resolves to an empty title.
		/// </summary>
		public async Task<OpenLensItem> ResolveAsync(OpenLensDocumentContext context, OpenLensItem item, CancellationToken cancellationToken)
		{
			if (item.IsResolved || item.ResolveData is not OpenLensAnchor anchor)
				return item;
			var factory = ProvideFactory;
			var current = editor;
			IReadOnlyList<OpenLensItem> created = factory == null || current == null ? Array.Empty<OpenLensItem>()
				: await CreateAsync(factory, current, context, new[] { anchor }, keepOthers: true, cancellationToken).ConfigureAwait(false);
			return created.Count > 0 ? created[0] with { LensId = item.LensId }
				: item with { Presentation = new OpenLensPresentation(string.Empty), ResolveData = null, IsResolved = true };
		}

		public static CodeLensElement ToElement(OpenLensDocumentContext context, OpenLensAnchor anchor, int textLength)
		{
			int start = Clamp(context.ResolveOffset(anchor.Range.Span.Start), textLength);
			int end = Math.Max(start, Clamp(context.ResolveOffset(anchor.Range.Span.End), textLength));
			return new CodeLensElement(anchor.Kind.ToString(), anchor.DisplayName ?? string.Empty, anchor.SymbolKey ?? anchor.AnchorId,
				new TextRange(start, end - start), Properties: anchor.Properties is { Count: > 0 } properties ? new Dictionary<string, string>(properties) : null,
				ProjectGuid: anchor.ProjectGuid);
		}

		/// <summary>The GUID of the project containing <paramref name="fileName"/>, or null for a file of no project.</summary>
		static Guid? ProjectGuidOf(string? fileName)
		{
			if (string.IsNullOrEmpty(fileName))
				return null;
			try {
				return SD.ProjectService.FindProjectContainingFile(ICSharpCode.Core.FileName.Create(fileName))?.IdGuid;
			} catch (Exception ex) {
				LoggingService.Warn("CodeLens: no project for " + fileName + ": " + ex.Message);
				return null;
			}
		}

		static int Clamp(int offset, int length) => Math.Min(Math.Max(offset, 0), length);
	}
}
