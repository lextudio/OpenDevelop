// Common document-scoped DDP calls. Designer adapters retain their runtime-specific payloads,
// but share the session/document identity envelope and the stable editing protocol here.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>
	/// Wraps the protocol operations whose request shape is identical for every out-of-process
	/// designer. Runtime adapters use their own calls for host-specific operations and document
	/// snapshots, then can delegate the ordinary edit lifecycle to this class.
	/// </summary>
	public sealed class DesignerDocumentRpcClient
	{
		DesignerHostProcessClient connection;

		public DesignerDocumentRpcClient(DesignerHostProcessClient connection, string sessionId, string documentId)
		{
			this.connection = connection ?? throw new ArgumentNullException(nameof(connection));
			SessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
			DocumentId = documentId ?? throw new ArgumentNullException(nameof(documentId));
		}

		public string SessionId { get; private set; }
		public string DocumentId { get; }

		/// <summary>Rebinds a surviving document lease after its shared host was recovered.</summary>
		public void ReplaceConnection(DesignerHostProcessClient replacement)
		{
			connection = replacement ?? throw new ArgumentNullException(nameof(replacement));
			SessionId = replacement.SessionId;
		}

		public Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, DesignerViewport? viewport = null, CancellationToken cancellationToken = default)
		{
			SetIdentity(snapshot);
			return connection.InvokeAsync<DesignerSessionState>("session/open", new { request = new DesignerDocumentRequest { Snapshot = snapshot, Viewport = viewport } }, cancellationToken, connection.OpenTimeout);
		}

		public Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, DesignerViewport? viewport = null, CancellationToken cancellationToken = default)
		{
			SetIdentity(snapshot);
			return connection.InvokeAsync<DesignerSessionState>("session/update", new { request = new DesignerDocumentRequest { Snapshot = snapshot, Viewport = viewport } }, cancellationToken);
		}

		public Task<DesignerEditSet> FlushAsync(long baseVersion, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerEditSet>("session/flush", new { sessionId = SessionId, documentId = DocumentId, baseVersion }, cancellationToken);

		public Task<DesignerSessionState> SetPropertyAsync(long baseVersion, string elementId, string propertyName, string value, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/set-property", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, value }, cancellationToken);

		public Task<DesignerSessionState> ResetPropertyAsync(long baseVersion, string elementId, string propertyName, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/reset-property", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName }, cancellationToken);

		public Task<DesignerSessionState> SetEventAsync(long baseVersion, string elementId, string eventName, string handlerName, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/set-event", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, eventName, handlerName }, cancellationToken);

		public Task<DesignerSessionState> AddElementAsync(long baseVersion, string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y, DesignerDropTarget? dropTarget = null, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/add-element", new { sessionId = SessionId, documentId = DocumentId, baseVersion, parentId, item, proposedName, x, y, dropTarget }, cancellationToken);

		public Task<DesignerSessionState> SetBoundsAsync(long baseVersion, string elementId, double x, double y, double width, double height, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/set-bounds", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, x, y, width, height }, cancellationToken);

		public Task<DesignerSessionState> DeleteElementsAsync(long baseVersion, string[] elementIds, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/delete-elements", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds }, cancellationToken);

		public Task<DesignerSessionState> RenameAsync(long baseVersion, string elementId, string newName, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/rename", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, newName }, cancellationToken);

		// The verbs below have one wire shape in every source-model designer that offers them (WPF, GTK, MewUI),
		// so they live here once instead of as a one-line copy per designer's own connection class.

		public Task<DesignerSessionState> UndoAsync(long baseVersion, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/undo", new { sessionId = SessionId, documentId = DocumentId, baseVersion }, cancellationToken);

		public Task<DesignerSessionState> RedoAsync(long baseVersion, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/redo", new { sessionId = SessionId, documentId = DocumentId, baseVersion }, cancellationToken);

		/// <summary>Moves an element among its siblings by <paramref name="delta"/> positions.</summary>
		public Task<DesignerSessionState> ReorderAsync(long baseVersion, string elementId, int delta, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/reorder", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, delta }, cancellationToken);

		/// <summary>Sets one property on several elements as one undo step.</summary>
		public Task<DesignerSessionState> SetPropertyManyAsync(long baseVersion, IReadOnlyList<string> elementIds, string propertyName, string value, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/set-property-many", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds, propertyName, value }, cancellationToken);

		/// <summary>Replaces an element's plain items (ComboBox/ListBox/...) from the shared list editor.</summary>
		public Task<DesignerSessionState> SetItemsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerCollectionItemEdit> items, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/set-items", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, items }, cancellationToken);

		/// <summary>Wraps sibling elements in a new container; the wrapper is <c>CreatedElementId</c> of the state.</summary>
		public Task<DesignerSessionState> WrapElementsAsync(long baseVersion, IReadOnlyList<string> elementIds, string containerType, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/wrap-elements", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds, containerType }, cancellationToken);

		/// <summary>Replaces a container with its children in place.</summary>
		public Task<DesignerSessionState> UnwrapElementAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/unwrap-element", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken);

		/// <summary>Serializes elements to source snippets for the clipboard (read-only).</summary>
		public Task<DesignerCopyResult> CopyElementsAsync(long baseVersion, IReadOnlyList<string> elementIds, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerCopyResult>("design/copy-elements", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds }, cancellationToken);

		/// <summary>Pastes snippets into the target or its nearest accepting ancestor, after <paramref name="afterId"/>
		/// when given. A host that predates <c>afterId</c> must keep working, so the argument is sent only when set.</summary>
		public Task<DesignerSessionState> PasteElementsAsync(long baseVersion, string targetId, IReadOnlyList<string> snippets, string? afterId = null, CancellationToken cancellationToken = default)
			=> afterId == null
				? connection.InvokeAsync<DesignerSessionState>("design/paste-elements", new { sessionId = SessionId, documentId = DocumentId, baseVersion, targetId, snippets }, cancellationToken)
				: connection.InvokeAsync<DesignerSessionState>("design/paste-elements", new { sessionId = SessionId, documentId = DocumentId, baseVersion, targetId, snippets, afterId }, cancellationToken);

		public Task<DesignerSessionState> SetThemeAsync(long baseVersion, string theme, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerSessionState>("design/theme", new { sessionId = SessionId, documentId = DocumentId, baseVersion, theme }, cancellationToken);

		public Task<DesignerHitTestResult> HitTestAsync(long baseVersion, double x, double y, CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<DesignerHitTestResult>("design/hit-test", new { sessionId = SessionId, documentId = DocumentId, baseVersion, x, y }, cancellationToken);

		public Task CloseAsync(CancellationToken cancellationToken = default)
			=> connection.InvokeAsync<object>("session/close", new { sessionId = SessionId, documentId = DocumentId }, cancellationToken, TimeSpan.FromSeconds(3), terminateHostOnTimeout: false);

		void SetIdentity(DesignerDocumentSnapshot snapshot)
		{
			if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
			snapshot.SessionId = SessionId;
			snapshot.DocumentId = DocumentId;
		}
	}
}
