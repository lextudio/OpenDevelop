#nullable enable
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
		/// <summary>The lenses of one request; installed at startup next to the tagger factory.</summary>
		public static Func<Type, string, string, IReadOnlyList<CodeLensElement>, CancellationToken, Task<IReadOnlyList<CodeLensResult>>>? ProvideFactory { get; set; }

		/// <summary>Runs a lens by its id.</summary>
		public static Func<Type, int, CancellationToken, Task<bool>>? ExecuteFactory { get; set; }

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
		ITextEditor? editor;
		string? fileName;
		IDisposable? registration;

		public ExtensionCodeLensProvider(Type providerType, int priority = 0)
		{
			ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
			this.priority = priority;
		}

		public Type ProviderType { get; }

		public string Id => ProviderIdOf(ProviderType.FullName!);

		/// <summary>After the built-in lenses (references, tests), ordered by the provider's priority.</summary>
		public int Order => 1000 + priority;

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
			var (text, projectGuid) = await SD.MainThread.InvokeAsync(() => (current.Document.Text, ProjectGuidOf(context.FileName))).ConfigureAwait(false);
			var elements = new List<CodeLensElement>(anchors.Count);
			foreach (OpenLensAnchor anchor in anchors)
				elements.Add(ToElement(context, anchor, text.Length) is var element && element.ProjectGuid == null ? element with { ProjectGuid = projectGuid } : element);
			IReadOnlyList<CodeLensResult> results;
			try {
				results = await factory(ProviderType, context.FileName, text, elements, cancellationToken).ConfigureAwait(false);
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
				if (result.Invokable) {
					int lensId = result.LensId;
					command = new OpenLensCommand("OpenLens.RunAction", (Action)(() => _ = ExecuteAsync(lensId)));
				}
				items.Add(new OpenLensItem(Id, Id + ":" + result.LensId, anchors[result.ElementIndex].AnchorId, Order,
					new OpenLensPresentation(result.Text ?? string.Empty, result.Tooltip, IconKey: result.Image), command, ResolveData: null, IsResolved: true));
			}
			return items;
		}

		/// <summary>Runs a clicked lens in the background; a failure is logged.</summary>
		internal async Task ExecuteAsync(int lensId)
		{
			var execute = ExecuteFactory;
			if (execute == null)
				return;
			try {
				await Task.Run(() => execute(ProviderType, lensId, CancellationToken.None)).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("CodeLens " + lensId + " of " + ProviderType.FullName + " failed: " + ex.Message);
			}
		}

		/// <summary>The lenses are resolved when provided.</summary>
		public Task<OpenLensItem> ResolveAsync(OpenLensDocumentContext context, OpenLensItem item, CancellationToken cancellationToken)
			=> Task.FromResult(item);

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
