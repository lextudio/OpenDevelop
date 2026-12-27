using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ICSharpCode.SharpDevelop.Designer.Remote;
using StreamJsonRpc;

namespace ICSharpCode.WpfDesign.SurfaceHost;

sealed class MultiDocumentWpfSurfaceHostService : IDesignerChildService
{
	readonly string expectedToken;
	readonly WpfHeadlessDispatcher dispatcher;

	/// <summary>The process id the IDE is told; WpfSurfaceHost.Run may set another one.</summary>
	internal int ProcessId { get; init; } = Environment.ProcessId;

	/// <summary>See <see cref="SurfaceTypeFinder"/>.</summary>
	internal System.Collections.Generic.IReadOnlySet<string>? RuntimeAssemblies { get; init; }
	#if !MICROSOFT_WPF
	/// <summary>Makes the GPU target of a document; null: a headless one of the desktop.</summary>
	internal Func<System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget>? CreateRenderTarget { get; init; }

	/// <summary>See <see cref="WpfSurfaceHostOptions.DrawFrame"/>.</summary>
	internal Func<System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget, int, int, byte[]>? DrawFrame { get; init; }
	#endif

	readonly ManualResetEventSlim shutdown = new(false);
	readonly DesignerDocumentRegistry<WpfSurfaceHostService> documents = new();

	public MultiDocumentWpfSurfaceHostService(string expectedToken, WpfHeadlessDispatcher dispatcher)
	{
		this.expectedToken = expectedToken;
		this.dispatcher = dispatcher;
	}

	[JsonRpcMethod("initialize")]
	public HostHandshake Initialize(string token, int protocolVersion, string sessionId)
	{
		DesignerHostHandshakeValidator.Validate(expectedToken, token, protocolVersion);
		documents.Initialize(sessionId);
		return new HostHandshake { ProtocolVersion = DesignerProtocol.Version, Runtime = RuntimeInformation.FrameworkDescription, ProcessId = ProcessId, SessionId = sessionId };
	}

	WpfSurfaceHostService Get(string requestSessionId, string documentId)
	{
		return documents.GetOrAdd(requestSessionId, documentId, () => {
			var service = new WpfSurfaceHostService(expectedToken, dispatcher) {
				ProcessId = ProcessId,
				RuntimeAssemblies = RuntimeAssemblies,
				#if !MICROSOFT_WPF
				CreateRenderTarget = CreateRenderTarget,
				DrawFrame = DrawFrame,
				#endif
			};
			service.Initialize(expectedToken, DesignerProtocol.Version, requestSessionId);
			return service;
		});
	}

	WpfSurfaceHostService Checked(string requestSessionId, string documentId)
	{
		var service = documents.Get(requestSessionId, documentId);
		// Application.Current.Resources holds one document's app resources at a time; an edit that
		// instantiates a control outside a parse (AddElement and friends) needs this document's.
		service.ActivateApplicationResources();
		return service;
	}

	[JsonRpcMethod("session/open")]
	public DesignerSessionState Open(DesignerDocumentRequest request) => Get(request.Snapshot.SessionId, request.Snapshot.DocumentId).Open(request);
	[JsonRpcMethod("session/update")]
	public DesignerSessionState Update(DesignerDocumentRequest request) => Checked(request.Snapshot.SessionId, request.Snapshot.DocumentId).Update(request);
	[JsonRpcMethod("session/flush")]
	public DesignerEditSet Flush(string sessionId, string documentId, long baseVersion) => Checked(sessionId, documentId).Flush(sessionId, documentId, baseVersion);
	[JsonRpcMethod("session/close")]
	public void Close(string sessionId, string documentId) => documents.Remove(sessionId, documentId, service => service.Close());
	[JsonRpcMethod("design/render")]
	public DesignerSessionState RenderAtScale(string sessionId, string documentId, long baseVersion, int scale, int? editScale = null) => Checked(sessionId, documentId).RenderAtScale(baseVersion, scale, editScale);
	[JsonRpcMethod("design/hit-test")]
	public DesignerHitTestResult HitTest(string sessionId, string documentId, long baseVersion, double x, double y) => Checked(sessionId, documentId).HitTest(sessionId, documentId, baseVersion, x, y);
	[JsonRpcMethod("design/set-property")]
	public DesignerSessionState SetProperty(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string value) => Checked(sessionId, documentId).SetProperty(baseVersion, elementId, propertyName, value);
	[JsonRpcMethod("design/reset-property")]
	public DesignerSessionState ResetProperty(string sessionId, string documentId, long baseVersion, string elementId, string propertyName) => Checked(sessionId, documentId).ResetProperty(baseVersion, elementId, propertyName);
	[JsonRpcMethod("design/set-event")]
	public DesignerSessionState SetEvent(string sessionId, string documentId, long baseVersion, string elementId, string eventName, string handlerName) => Checked(sessionId, documentId).SetEvent(baseVersion, elementId, eventName, handlerName);
	[JsonRpcMethod("design/set-binding-path")]
	public DesignerSessionState SetBindingPath(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string path, int childIndex = -1) => Checked(sessionId, documentId).SetBindingPath(baseVersion, elementId, propertyName, path, childIndex);
	[JsonRpcMethod("design/set-binding-items")]
	public DesignerSessionState SetBindingItems(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, DesignerCollectionItemEdit[] items) => Checked(sessionId, documentId).SetBindingItems(baseVersion, elementId, propertyName, items);
	[JsonRpcMethod("design/set-binding-mode")]
	public DesignerSessionState SetBindingMode(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string mode, int childIndex = -1) => Checked(sessionId, documentId).SetBindingMode(baseVersion, elementId, propertyName, mode, childIndex);
	[JsonRpcMethod("design/set-binding-update-source-trigger")]
	public DesignerSessionState SetBindingUpdateSourceTrigger(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string trigger, int childIndex = -1) => Checked(sessionId, documentId).SetBindingUpdateSourceTrigger(baseVersion, elementId, propertyName, trigger, childIndex);
	[JsonRpcMethod("design/set-binding-element-name")]
	public DesignerSessionState SetBindingElementName(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string elementName, int childIndex = -1) => Checked(sessionId, documentId).SetBindingElementName(baseVersion, elementId, propertyName, elementName, childIndex);
	[JsonRpcMethod("design/set-binding-relative-source")]
	public DesignerSessionState SetBindingRelativeSource(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string relativeSource, int childIndex = -1) => Checked(sessionId, documentId).SetBindingRelativeSource(baseVersion, elementId, propertyName, relativeSource, childIndex);
	[JsonRpcMethod("design/set-binding-ancestor-level")]
	public DesignerSessionState SetBindingAncestorLevel(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, int level) => Checked(sessionId, documentId).SetBindingAncestorLevel(baseVersion, elementId, propertyName, level);
	[JsonRpcMethod("design/set-binding-source")]
	public DesignerSessionState SetBindingSource(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string resourceKey, int childIndex = -1) => Checked(sessionId, documentId).SetBindingSource(baseVersion, elementId, propertyName, resourceKey, childIndex);
	[JsonRpcMethod("design/set-binding-notify-on-validation-error")]
	public DesignerSessionState SetBindingNotifyOnValidationError(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, bool notify) => Checked(sessionId, documentId).SetBindingNotifyOnValidationError(baseVersion, elementId, propertyName, notify);
	[JsonRpcMethod("design/set-binding-validation-option")]
	public DesignerSessionState SetBindingValidationOption(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string optionName, bool enabled, int childIndex = -1) => Checked(sessionId, documentId).SetBindingValidationOption(baseVersion, elementId, propertyName, optionName, enabled, childIndex);
	[JsonRpcMethod("design/set-binding-text-option")]
	public DesignerSessionState SetBindingTextOption(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string optionName, string value, int childIndex = -1) => Checked(sessionId, documentId).SetBindingTextOption(baseVersion, elementId, propertyName, optionName, value, childIndex);
	[JsonRpcMethod("design/set-binding-converter")]
	public DesignerSessionState SetBindingConverter(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string resourceKey, int childIndex = -1) => Checked(sessionId, documentId).SetBindingConverter(baseVersion, elementId, propertyName, resourceKey, childIndex);
	[JsonRpcMethod("design/set-items")]
	public DesignerSessionState SetItems(string sessionId, string documentId, long baseVersion, string elementId, DesignerCollectionItemEdit[] items) => Checked(sessionId, documentId).SetItems(baseVersion, elementId, items);
	[JsonRpcMethod("design/set-grid-view-columns")]
	public DesignerSessionState SetGridViewColumns(string sessionId, string documentId, long baseVersion, string elementId, DesignerCollectionItemEdit[] items) => Checked(sessionId, documentId).SetGridViewColumns(baseVersion, elementId, items);
	[JsonRpcMethod("design/set-tree-items")]
	public DesignerSessionState SetTreeItems(string sessionId, string documentId, long baseVersion, string elementId, DesignerTreeItemEdit[] items) => Checked(sessionId, documentId).SetTreeItems(baseVersion, elementId, items);
	[JsonRpcMethod("design/set-menu-items")]
	public DesignerSessionState SetMenuItems(string sessionId, string documentId, long baseVersion, string elementId, DesignerTreeItemEdit[] items) => Checked(sessionId, documentId).SetMenuItems(baseVersion, elementId, items);
	[JsonRpcMethod("design/set-strip-items")]
	public DesignerSessionState SetStripItems(string sessionId, string documentId, long baseVersion, string elementId, DesignerCollectionItemEdit[] items) => Checked(sessionId, documentId).SetStripItems(baseVersion, elementId, items);
	[JsonRpcMethod("design/wrap-elements")]
	public DesignerSessionState WrapElements(string sessionId, string documentId, long baseVersion, string[] elementIds, string containerType) => Checked(sessionId, documentId).WrapElements(baseVersion, elementIds, containerType);
	[JsonRpcMethod("design/unwrap-element")]
	public DesignerSessionState UnwrapElement(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).UnwrapElement(baseVersion, elementId);
	[JsonRpcMethod("design/set-z-order")]
	public DesignerSessionState SetZOrder(string sessionId, string documentId, long baseVersion, string elementId, string placement) => Checked(sessionId, documentId).SetZOrder(baseVersion, elementId, placement);
	[JsonRpcMethod("design/set-binding-delay")]
	public DesignerSessionState SetBindingDelay(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, int delay, int childIndex = -1) => Checked(sessionId, documentId).SetBindingDelay(baseVersion, elementId, propertyName, delay, childIndex);
	[JsonRpcMethod("design/add-element")]
	public DesignerSessionState AddElement(string sessionId, string documentId, long baseVersion, string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y, DesignerDropTarget dropTarget) => Checked(sessionId, documentId).AddElement(baseVersion, parentId, item, proposedName, x, y, dropTarget);
	[JsonRpcMethod("design/add-menu-item")]
	public DesignerSessionState AddMenuItem(string sessionId, string documentId, long baseVersion, string parentId, string header) => Checked(sessionId, documentId).AddMenuItem(baseVersion, parentId, header);
	[JsonRpcMethod("design/move-element")]
	public DesignerSessionState MoveElement(string sessionId, string documentId, long baseVersion, string elementId, int delta) => Checked(sessionId, documentId).MoveElement(baseVersion, elementId, delta);
	[JsonRpcMethod("design/add-strip-item")]
	public DesignerSessionState AddStripItem(string sessionId, string documentId, long baseVersion, string parentId, string text) => Checked(sessionId, documentId).AddStripItem(baseVersion, parentId, text);
	[JsonRpcMethod("design/set-bounds")]
	public DesignerSessionState SetBounds(string sessionId, string documentId, long baseVersion, string elementId, double x, double y, double width, double height) => Checked(sessionId, documentId).SetBounds(baseVersion, elementId, x, y, width, height);
	[JsonRpcMethod("design/set-bounds-batch")]
	public DesignerSessionState SetBoundsBatch(string sessionId, string documentId, long baseVersion, DesignerBoundsEdit[] edits) => Checked(sessionId, documentId).SetBoundsBatch(baseVersion, edits);
	[JsonRpcMethod("design/set-layout-inset")]
	public DesignerSessionState SetLayoutInset(string sessionId, string documentId, long baseVersion, string elementId, string kind, string edge, double value) => Checked(sessionId, documentId).SetLayoutInset(baseVersion, elementId, kind, edge, value);
	[JsonRpcMethod("design/toggle-layout-inset-anchor")]
	public DesignerSessionState ToggleLayoutInsetAnchor(string sessionId, string documentId, long baseVersion, string elementId, string edge) => Checked(sessionId, documentId).ToggleLayoutInsetAnchor(baseVersion, elementId, edge);
	[JsonRpcMethod("design/query-grid-guides")]
	public DesignerGridGuides QueryGridGuides(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).QueryGridGuides(baseVersion, elementId);
	[JsonRpcMethod("design/set-grid-track-size")]
	public DesignerSessionState SetGridTrackSize(string sessionId, string documentId, long baseVersion, string elementId, bool isRow, int index, double pixels) => Checked(sessionId, documentId).SetGridTrackSize(baseVersion, elementId, isRow, index, pixels);
	[JsonRpcMethod("design/copy-elements")]
	public DesignerCopyResult CopyElements(string sessionId, string documentId, long baseVersion, string[] elementIds) => Checked(sessionId, documentId).CopyElements(baseVersion, elementIds);
	[JsonRpcMethod("design/paste-elements")]
	public DesignerSessionState PasteElements(string sessionId, string documentId, long baseVersion, string targetId, string[] snippets) => Checked(sessionId, documentId).PasteElements(baseVersion, targetId, snippets);
	[JsonRpcMethod("design/paste-elements-at")]
	public DesignerSessionState PasteElementsAt(string sessionId, string documentId, long baseVersion, string canvasId, string[] snippets, double x, double y) => Checked(sessionId, documentId).PasteElementsAt(baseVersion, canvasId, snippets, x, y);
	[JsonRpcMethod("design/paste-elements-into-cell")]
	public DesignerSessionState PasteElementsIntoCell(string sessionId, string documentId, long baseVersion, string gridId, string[] snippets, double x, double y) => Checked(sessionId, documentId).PasteElementsIntoCell(baseVersion, gridId, snippets, x, y);
	[JsonRpcMethod("design/create-empty-style")]
	public DesignerSessionState CreateEmptyStyle(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).CreateEmptyStyle(baseVersion, elementId);
	[JsonRpcMethod("design/create-based-on-style")]
	public DesignerSessionState CreateBasedOnStyle(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).CreateBasedOnStyle(baseVersion, elementId);
	[JsonRpcMethod("design/copy-theme-style")]
	public DesignerSessionState CopyThemeStyle(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).CopyThemeStyle(baseVersion, elementId);
	[JsonRpcMethod("design/create-empty-template")]
	public DesignerSessionState CreateEmptyTemplate(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).CreateEmptyTemplate(baseVersion, elementId);
	[JsonRpcMethod("design/move-into")]
	public DesignerSessionState MoveInto(string sessionId, string documentId, long baseVersion, string[] elementIds, string targetId, string? afterId) => Checked(sessionId, documentId).MoveInto(baseVersion, elementIds, targetId, afterId);
	[JsonRpcMethod("design/clone-into")]
	public DesignerSessionState CloneInto(string sessionId, string documentId, long baseVersion, string elementId, string targetId, string? afterId) => Checked(sessionId, documentId).CloneInto(baseVersion, elementId, targetId, afterId);
	[JsonRpcMethod("design/set-design-time-flag")]
	public DesignerSessionState SetDesignTimeFlag(string sessionId, string documentId, long baseVersion, string elementId, string flag, bool value) => Checked(sessionId, documentId).SetDesignTimeFlag(baseVersion, elementId, flag, value);
	[JsonRpcMethod("design/set-brush")]
	public DesignerSessionState SetBrush(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, DesignerBrushInfo brush) => Checked(sessionId, documentId).SetBrush(baseVersion, elementId, propertyName, brush);
	[JsonRpcMethod("design/set-transform")]
	public DesignerSessionState SetTransform(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, DesignerTransformOp[] ops) => Checked(sessionId, documentId).SetTransform(baseVersion, elementId, propertyName, ops);
	[JsonRpcMethod("design/set-rich-text")]
	public DesignerSessionState SetRichText(string sessionId, string documentId, long baseVersion, string elementId, DesignerRichTextRun[] runs) => Checked(sessionId, documentId).SetRichText(baseVersion, elementId, runs);
	[JsonRpcMethod("design/set-resource-reference")]
	public DesignerSessionState SetResourceReference(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string kind, string key) => Checked(sessionId, documentId).SetResourceReference(baseVersion, elementId, propertyName, kind, key);
	[JsonRpcMethod("design/copy-template")]
	public DesignerSessionState CopyTemplate(string sessionId, string documentId, long baseVersion, string elementId) => Checked(sessionId, documentId).CopyTemplate(baseVersion, elementId);
	[JsonRpcMethod("design/convert-to-resource")]
	public DesignerSessionState ConvertToResource(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string key) => Checked(sessionId, documentId).ConvertToResource(baseVersion, elementId, propertyName, key);
	[JsonRpcMethod("design/set-grid-track-unit")]
	public DesignerSessionState SetGridTrackUnit(string sessionId, string documentId, long baseVersion, string elementId, bool isRow, int index, string unit) => Checked(sessionId, documentId).SetGridTrackUnit(baseVersion, elementId, isRow, index, unit);
	[JsonRpcMethod("design/set-grid-tracks")]
	public DesignerSessionState SetGridTracks(string sessionId, string documentId, long baseVersion, string elementId, bool isRow, DesignerCollectionItemEdit[] tracks) => Checked(sessionId, documentId).SetGridTracks(baseVersion, elementId, isRow, tracks);
	[JsonRpcMethod("design/split-grid-track")]
	public DesignerSessionState SplitGridTrack(string sessionId, string documentId, long baseVersion, string elementId, bool isRow, double position) => Checked(sessionId, documentId).SplitGridTrack(baseVersion, elementId, isRow, position);
	[JsonRpcMethod("design/delete-elements")]
	public DesignerSessionState DeleteElements(string sessionId, string documentId, long baseVersion, string[] elementIds) => Checked(sessionId, documentId).DeleteElements(baseVersion, elementIds);
	[JsonRpcMethod("design/rename")]
	public DesignerSessionState Rename(string sessionId, string documentId, long baseVersion, string elementId, string newName) => Checked(sessionId, documentId).Rename(baseVersion, elementId, newName);
	[JsonRpcMethod("design/theme")]
	public DesignerSessionState SetTheme(string sessionId, string documentId, long baseVersion, string theme) => Checked(sessionId, documentId).SetTheme(baseVersion, theme);
	[JsonRpcMethod("design/select")]
	public DesignerSessionState Select(string sessionId, string documentId, long baseVersion, string? elementId) => Checked(sessionId, documentId).Select(baseVersion, elementId);

	[JsonRpcMethod("ping")]
	public void Ping() { }
	[JsonRpcMethod("shutdown")]
	public void Shutdown()
	{
		documents.CloseAll(service => service.Close());
		shutdown.Set();
	}
	public void WaitForShutdown() => shutdown.Wait();
	public void OnParentDisconnected() => shutdown.Set();
}
