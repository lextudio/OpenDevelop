// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Widgets;
using ICSharpCode.SharpDevelop.WinForms;
using ICSharpCode.SharpDevelop.Workbench;
using Xceed.Wpf.Toolkit.PropertyGrid;
using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.FormsDesigner.Gui;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.FormsDesigner.OutOfProcess;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Workspaces;
using ICSharpCode.SharpDevelop.Extensibility;

namespace ICSharpCode.FormsDesigner
{
	internal sealed record FormsPropertyEditOutcome(bool Accepted, string? Error);

	public partial class FormsDesignerViewContent : AbstractViewContentHandlingLoadErrors, IClipboardHandler, IUndoHandler, IHasPropertyContainer, IContextHelpProvider, IToolsHost, IFileDocumentProvider, IOutlineContentHost, IPendingEdits
	{
		// The SideBar-backed drag-from-toolbox panel (ToolboxProvider.FormsDesignerSideBar) stays
		// unused - Services.ToolboxService (the real System.Drawing.Design.IToolboxService the
		// .NET Design API talks to) doesn't depend on it. Instead, the shared WPF Toolbox pad
		// (ICSharpCode.WpfDesign.AddIn.WpfToolbox, which also hosts the XAML designer's palette)
		// is reused for WinForms controls too, via ToolsContent below - dropping onto a WinForms
		// design surface (hosted in the out-of-process FormsDesigner.Host process) goes through
		// THIS IToolboxService instance. The two AddIns deliberately have NO compile-time
		// reference to each other - they coordinate entirely through services registered into the
		// global SD.Services (Base project): WpfToolbox registers ISharedToolboxHost, this class
		// registers IToolboxService, and each resolves the other's contribution by service lookup
		// instead of a direct type reference (see ToolsPad.cs's ISharedToolboxHost doc comment).
		static readonly ToolboxService toolboxService = new ToolboxService();

		static FormsDesignerViewContent()
		{
			SD.Services.AddService(typeof(System.Drawing.Design.IToolboxService), toolboxService);
		}

		bool disposing;
		
		readonly IViewContent primaryViewContent;
		readonly IDesignerLoaderProvider loaderProvider;
		readonly ResourceStore resourceStore;
		FormsDesignerHostClient remoteClient;
		RemoteFormsDesignerControl remoteControl;
		long remoteDocumentVersion;
		// Guards against a superseded async load applying stale state (e.g. the user switched
		// tabs/files again, or edited the source, before an in-flight acquire+open completed) -
		// see doc/technotes/designer-common.md's Design-tab-activation convention.
		long loadGeneration;
		RemoteDocumentSet lastLoadedDocuments;
		// The documents the current (latest-generation) load was started with, until it finishes either
		// way. A Load with the same documents while it is still running is the same request again - in
		// the side-by-side workbench that is simply focus moving between the panes - and must wait for
		// it rather than supersede it with an identical one.
		RemoteDocumentSet inFlightDocuments;
		bool pendingCustomToolboxRefresh;
		EditHistory<RemoteDocumentSet> remoteHistory;
		readonly HostFileNames<OpenedFile> hostFiles = new();
		// Every call that reads or changes the hosted document goes through this queue: the dispatcher never waits for the
		// host, and an operation sees the document as the ones before it left it.
		DesignerOperationQueue remoteOperations = new DesignerOperationQueue();
		System.Threading.Tasks.Task<FormsPropertyEditOutcome> lastRemoteEdit = System.Threading.Tasks.Task.FromResult(new FormsPropertyEditOutcome(true, null));
		long remoteEditSequence;
		// Why one of the pending edits was not made; forgotten with the first edit after an idle time.
		string failedRemoteEdit;
		bool loadWhenIdle, forceLoadWhenIdle;
		readonly DesignerCommandController commands = new DesignerCommandController();
		
		readonly DesignerSourceCodeStorage sourceCodeStorage;

		// The in-process DesignerSurface/IDesignerHost has been removed (the WinForms designer
		// is exclusively out-of-process since 2026-08, see doc/technotes/winforms-designer.md).
		// This member is kept only as a degenerate API for legacy consumers such as
		// WixBinding's WixDialogDesigner, which guards on "Host != null" to decide whether a
		// designer is loaded; with no in-process host there is never one.
		public IDesignerHost Host {
			get {
				return null;
			}
		}

		internal bool IsRemoteDesignerLoaded => remoteClient?.IsAlive == true && remoteControl?.State?.Accepted == true;
		internal int RemoteDesignerProcessId => remoteClient?.ProcessId ?? 0;
		internal DesignerSessionState RemoteDesignerState => remoteControl?.State;

		/// <summary>The design surface, as a routed-command target - it owns the clipboard
		/// CommandBindings (see BindHostedViewCommands).</summary>
		internal System.Windows.IInputElement RemoteDesignSurface => remoteControl;

		/// <summary>The currently selected component name on the remote design surface.</summary>
		internal RemoteFormsDesignerControl RemoteDesignerControl => remoteControl;
		internal string RemoteDesignerSelectedComponent => remoteControl?.SelectedComponentName ?? "";

		/// <summary>Short backend label for the toolbar ("WinForms" / "LibreWinForms").</summary>
		internal string BackendName => remoteControl?.BackendName ?? FormsDesignerHostClient.GetBackendName(GetProjectBackend());

		/// <summary>Surface geometry (frame/selection/handle/element) for integration tests.</summary>
		internal DesignerSurfaceGeometry? RemoteSurfaceGeometry
			=> remoteControl?.SurfaceGeometry();

		internal bool TryGetRemoteComponentScreenBounds(string componentName, out System.Windows.Rect bounds)
		{
			bounds = System.Windows.Rect.Empty;
			return remoteControl?.TryGetComponentScreenBounds(componentName, out bounds) == true;
		}

		internal bool TryGetRemoteTabHeaderScreenBounds(string tabControlName, int tabIndex, out System.Windows.Rect bounds)
		{
			bounds = System.Windows.Rect.Empty;
			return remoteControl?.TryGetTabHeaderScreenBounds(tabControlName, tabIndex, out bounds) == true;
		}

		internal void SetRemoteProperty(string componentName, string propertyName, string value)
		{
			_ = SetRemotePropertyAsync(componentName, propertyName, value);
		}

		internal System.Threading.Tasks.Task<FormsPropertyEditOutcome> SetRemotePropertyAsync(string componentName, string propertyName, string value)
		{
			if (propertyName is LanguageProperty or LocalizableProperty && IsRootWithLanguages(componentName))
				return SetLocalizationAsync(componentName, propertyName, value);
			var edit = QueueRemotePropertyEdit(version => remoteClient.SetPropertyAsync(version, componentName, propertyName, value,
				System.Threading.CancellationToken.None));
			return ForgetWhenAnsweredAsync(pendingPropertyValues.Begin(componentName, propertyName, value));

			async System.Threading.Tasks.Task<FormsPropertyEditOutcome> ForgetWhenAnsweredAsync(IDisposable pending)
			{
				// The refresh that shows the host's answer runs at a lower priority, so after this.
				using (pending)
					return await edit;
			}
		}

		// What the Properties pad shows when it builds its rows anew before the host has answered the last edit.
		readonly PendingPropertyValues<string> pendingPropertyValues = new();

		/// <summary>Replaces a list control's string Items through the host's design/set-items, as
		/// one undoable designer edit.</summary>
		internal void SetRemoteItems(string componentName, IReadOnlyList<DesignerCollectionItemEdit> items, string? propertyName = null)
		{
			_ = SetRemoteItemsAsync(componentName, items, propertyName);
		}

		internal System.Threading.Tasks.Task<FormsPropertyEditOutcome> SetRemoteItemsAsync(string componentName, IReadOnlyList<DesignerCollectionItemEdit> items, string? propertyName = null)
		{
			return QueueRemotePropertyEdit(version => remoteClient.SetItemsAsync(version, componentName, items,
				System.Threading.CancellationToken.None, propertyName));
		}

		/// <summary>Assigns a string[] property (TextBox.Lines) through the host's
		/// design/set-string-array, as one undoable designer edit.</summary>
		internal void SetRemoteStringArray(string componentName, string propertyName, IReadOnlyList<string> values)
		{
			_ = SetRemoteStringArrayAsync(componentName, propertyName, values);
		}

		internal System.Threading.Tasks.Task<FormsPropertyEditOutcome> SetRemoteStringArrayAsync(string componentName, string propertyName, IReadOnlyList<string> values)
		{
			return QueueRemotePropertyEdit(version => remoteClient.SetStringArrayAsync(version, componentName, propertyName, values,
				System.Threading.CancellationToken.None));
		}

		/// <summary>A divider drag through the host's design/resize-table-layout-track, as one
		/// undoable designer edit.</summary>
		internal void ResizeRemoteTableLayoutTrack(string componentName, bool isRow, int index, double size)
		{
			_ = QueueRemotePropertyEdit(version => remoteClient.ResizeTableLayoutTrackAsync(version, componentName, isRow, index, size,
				System.Threading.CancellationToken.None));
		}

		internal void ResetRemoteProperty(string componentName, string propertyName)
		{
			_ = QueueRemotePropertyEdit(version => remoteClient.ResetPropertyAsync(version, componentName, propertyName,
				System.Threading.CancellationToken.None));
		}

		System.Threading.Tasks.Task<FormsPropertyEditOutcome> QueueRemotePropertyEdit(Func<long, System.Threading.Tasks.Task<DesignerSessionState>> edit)
		{
			if (remoteControl == null)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
			if (!remoteControl.Dispatcher.CheckAccess())
				return System.Threading.Tasks.TaskExtensions.Unwrap(remoteControl.Dispatcher.InvokeAsync(() => QueueRemotePropertyEdit(edit)).Task);
			return ReportPropertyEditAsync(OutcomeOf(ExecuteRemoteEditAsync(() => edit(remoteDocumentVersion))));
		}

		/// <summary>What this designer says in the status bar, until the next selection or edit.</summary>
		readonly StatusNote statusNote = new(() => SD.StatusBar.CurrentMessage,
			message => SD.StatusBar.SetMessage(message ?? "${res:MainWindow.StatusBar.ReadyMessage}"));

		async System.Threading.Tasks.Task<FormsPropertyEditOutcome> ReportPropertyEditAsync(System.Threading.Tasks.Task<FormsPropertyEditOutcome> edit)
		{
			var outcome = await edit;
			if (!outcome.Accepted) {
				AddInLog.Log.Warn("WinForms designer property edit rejected: " + outcome.Error);
				statusNote.Show(outcome.Error);
				QueuePropertyPadRefresh();
			}
			return outcome;
		}

		async System.Threading.Tasks.Task<FormsPropertyEditOutcome> OutcomeOf(System.Threading.Tasks.Task edit)
		{
			try {
				await edit;
				return new FormsPropertyEditOutcome(true, null);
			} catch (Exception exception) {
				failedRemoteEdit ??= exception.Message;
				return new FormsPropertyEditOutcome(false, exception.Message);
			}
		}

		bool IPendingEdits.HasPendingEdits => remoteOperations.PendingEdits > 0;

		async System.Threading.Tasks.Task IPendingEdits.WhenEditsLandedAsync()
		{
			await remoteOperations.WhenIdle();
			await lastRemoteEdit;
			if (failedRemoteEdit != null)
				throw new InvalidOperationException(failedRemoteEdit);
		}

		internal long RemotePropertyEditSequence => remoteEditSequence;

		internal async System.Threading.Tasks.Task<FormsPropertyEditOutcome> WaitForRemotePropertyEditsAsync(long observedSequence)
			=> remoteEditSequence == observedSequence ? new FormsPropertyEditOutcome(true, null) : await lastRemoteEdit;

		/// <summary>Completes when the host has answered everything asked for so far.</summary>
		internal System.Threading.Tasks.Task WhenRemoteIdleAsync() => remoteOperations.WhenIdle();

		/// <summary>Shows the error of an operation that a gesture or menu command started and nobody waits for. An answer
		/// for a designer that has been closed or reloaded meanwhile is no error.</summary>
		static async void ReportRemoteErrors(System.Threading.Tasks.Task operation)
		{
			try {
				await operation;
			} catch (OperationCanceledException exception) {
				AddInLog.Log.Debug("Forms designer: " + exception.Message);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>Replaces the bytes of a proven, existing resource-backed image as one IDE-owned
		/// document transaction. The child only receives the completed resource snapshot; it never
		/// receives a resource-writing RPC or filesystem authority.</summary>
		internal System.Threading.Tasks.Task ReplaceRemoteResourceImageAsync(string componentName, DesignerPropertyInfo property, byte[] imageBytes)
		{
			EnsureRemoteDesignerLoaded();
			return ReplaceRemoteDocumentsAsync(target =>
				ReplaceResourceImage(target, componentName, CurrentRemoteProperty(componentName, property.Name), imageBytes));
		}

		/// <summary>What the host said last about a property. An edit asks when its turn comes: what the Properties pad showed when
		/// the user started it can be older than the edits that ran before.</summary>
		DesignerPropertyInfo CurrentRemoteProperty(string componentName, string propertyName)
			=> RemoteDesignerState?.Components.FirstOrDefault(component => component.Name == componentName)
				?.Properties.FirstOrDefault(item => String.Equals(item.Name, propertyName, StringComparison.Ordinal))
				?? throw new InvalidOperationException("The property no longer exists: " + componentName + "." + propertyName);

		void ReplaceResourceImage(RemoteDocumentSet target, string componentName, DesignerPropertyInfo property, byte[] imageBytes)
		{
			if (!String.Equals(property.EditorKind, "ResourceImage", StringComparison.Ordinal)
				|| String.IsNullOrEmpty(property.ResourceFileName) || String.IsNullOrEmpty(property.ResourceKey))
				throw new InvalidOperationException("This property is not an editable resource image.");
			// Resource provenance originates in the child, but it is not a write capability. Limit
			// it to the property currently being edited and the standard WinForms resource naming
			// convention. "$this" is the conventional ApplyResources key for the form root.
			var expectedSuffix = "." + property.Name;
			if (!property.ResourceKey.EndsWith(expectedSuffix, StringComparison.Ordinal)
				|| (property.ResourceKey[..^expectedSuffix.Length] != componentName
					&& property.ResourceKey[..^expectedSuffix.Length] != "$this"))
				throw new InvalidOperationException("The image resource does not belong to this property.");
			var resource = Files.FirstOrDefault(file => !sourceCodeStorage.ContainsFile(file)
				&& file == hostFiles.Find(property.ResourceFileName));
			if (resource == null)
				throw new InvalidOperationException("The image resource is not part of this designer document.");

			target.ResourceBytes[resource] = resourceStore.CreateExistingImageReplacement(resource, property.ResourceKey, imageBytes);
		}

		/// <summary>Changes the IDE's own copy of the documents and hands the host the result, as one undoable edit.</summary>
		System.Threading.Tasks.Task ReplaceRemoteDocumentsAsync(Action<RemoteDocumentSet> change)
			=> ReplaceRemoteDocumentsAsync(() => System.Threading.Tasks.Task.FromResult(change));

		/// <summary>The same for a change that the host helps to prepare. The documents are read after that, so that a text typed
		/// meanwhile is part of them.</summary>
		System.Threading.Tasks.Task ReplaceRemoteDocumentsAsync(Func<System.Threading.Tasks.Task<Action<RemoteDocumentSet>>> prepare)
			=> RunRemoteEditAsync(async () => {
				EnsureRemoteDesignerLoaded();
				var client = remoteClient;
				var control = remoteControl;
				var change = await prepare();
				EnsureStillShown(client, control);
				var target = CaptureRemoteDocuments();
				change(target);
				// Only the target has changed so far. The change can have made the form's .resx file, though, and Undo has to know what was in it before.
				var before = CaptureRemoteDocuments();
				var state = await RestoreRemoteDocumentsAsync(target);
				remoteHistory.Add(before, lastLoadedDocuments);
				// The child has already accepted a complete document snapshot. Use the same post-commit
				// presentation path as undo/redo: a flush here could fail after acceptance and falsely
				// report this committed resource edit as rejected.
				ApplyRestoredRemoteState(state);
				return state;
			});

		internal System.Threading.Tasks.Task CreateRemoteResourceImageAsync(string componentName, DesignerPropertyInfo property, byte[] imageBytes)
		{
			EnsureRemoteDesignerLoaded();
			return ReplaceRemoteDocumentsAsync(target => {
				var current = CurrentRemoteProperty(componentName, property.Name);
				// An edit that ran before this one can have given the property its resource.
				if (OwnResource(current) == null) {
					// Instead of an image of the project's resources.
					SetImageAssignment(target, componentName, current, "");
					CreateResourceImage(target, componentName, current, imageBytes);
				}
				else
					ReplaceResourceImage(target, componentName, current, imageBytes);
			});
		}

		void CreateResourceImage(RemoteDocumentSet target, string componentName, DesignerPropertyInfo property, byte[] imageBytes)
		{
			if (property.TypeName is not ("System.Drawing.Image" or "System.Drawing.Bitmap" or "System.Drawing.Icon"))
				throw new InvalidOperationException("This property cannot create a resource image.");
			var type = property.TypeName + ", System.Drawing.Common";
			var source = DesignerCodeFile;
			var rootName = RemoteDesignerState?.Components.FirstOrDefault(component => String.IsNullOrEmpty(component.Parent)
				&& component.IsControl && !component.IsTrayComponent)?.Name;
			var targetExpression = componentName == rootName ? "$this" : componentName;
			var key = targetExpression + "." + property.Name;
			var bind = ResourceImageSourceBinding.TryAddBinding(target.SourceTexts[source], IsVisualBasicForm,
				targetExpression, property.Name, property.TypeName, key, out var text, out var error);
			if (!bind) throw new InvalidOperationException(error);
			var resource = Files.FirstOrDefault(file => !sourceCodeStorage.ContainsFile(file)
				&& String.Equals(Path.GetExtension(file.FileName), ".resx", StringComparison.OrdinalIgnoreCase))
				?? resourceStore.GetOrCreateNeutralResource();
			target.SourceTexts[source] = text;
			target.ResourceBytes[resource] = resourceStore.CreateImageEntry(resource, key, type, imageBytes);
		}

		/// <summary>Replaces an ImageList's images as one IDE-owned document transaction: the host builds the <c>ImageStream</c> resx entry (it only
		/// returns it), and the IDE writes that entry into the form's .resx and rewrites the stream binding and <c>SetKeyName</c> keys in the designer
		/// source, then hands the child the completed snapshot. An empty list removes the binding and the entry.</summary>
		internal System.Threading.Tasks.Task SetRemoteImageListAsync(string componentName, string propertyName, IReadOnlyList<DesignerImageListEntry> images, string imageSize, string colorDepth)
			=> ReplaceRemoteDocumentsAsync(() => PrepareImageListAsync(componentName, CurrentRemoteProperty(componentName, propertyName), images, imageSize, colorDepth));

		/// <summary>The image list as the host shows it when every edit asked for so far has ended.</summary>
		internal async System.Threading.Tasks.Task<IImageListProperty> GetRemoteImageListAsync(string componentName, string propertyName)
		{
			await WhenRemoteIdleAsync();
			EnsureRemoteDesignerLoaded();
			return new RemotePropertyDescriptor(this, componentName, CurrentRemoteProperty(componentName, propertyName));
		}

		async System.Threading.Tasks.Task<Action<RemoteDocumentSet>> PrepareImageListAsync(string componentName, DesignerPropertyInfo property, IReadOnlyList<DesignerImageListEntry> images, string imageSize, string colorDepth)
		{
			if (!String.Equals(property.EditorKind, "ImageListImages", StringComparison.Ordinal))
				throw new InvalidOperationException("This property is not an editable image list.");
			var streamKey = componentName + ".ImageStream";
			if (!String.IsNullOrEmpty(property.ResourceKey) && !String.Equals(property.ResourceKey, streamKey, StringComparison.Ordinal))
				throw new InvalidOperationException("The image list's stream resource does not belong to this component.");
			var resources = Files.Where(file => !sourceCodeStorage.ContainsFile(file)
				&& String.Equals(Path.GetExtension(file.FileName), ".resx", StringComparison.OrdinalIgnoreCase)).ToList();
			var resource = String.IsNullOrEmpty(property.ResourceFileName)
				? resources.FirstOrDefault()
				: resources.FirstOrDefault(file => file == hostFiles.Find(property.ResourceFileName));
			var size = (imageSize ?? "").Split(',');
			if (size.Length != 2 || !Int32.TryParse(size[0], out var width) || !Int32.TryParse(size[1], out var height)
				|| width is < 1 or > 256 || height is < 1 or > 256)
				throw new InvalidOperationException("The image list's size must be between 1 and 256.");
			if (colorDepth is not ("Depth4Bit" or "Depth8Bit" or "Depth16Bit" or "Depth24Bit" or "Depth32Bit"))
				throw new InvalidOperationException("The image list's color depth is unknown.");
			var sizeChanged = !String.Equals(property.ImageListSize, imageSize, StringComparison.Ordinal);
			var colorDepthChanged = !String.Equals(property.ImageListColorDepth, colorDepth, StringComparison.Ordinal);
			DesignerImageListResource built = null;
			if (images.Count > 0) {
				built = await remoteClient.BuildImageListResourceAsync(images, width, height, colorDepth,
					System.Threading.CancellationToken.None);
				if (!built.Accepted)
					throw new InvalidOperationException(built.Error);
				if (!String.Equals(built.MimeType, ResxImageResourceEditor.BinaryObjectMimeType, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("The designer host returned an unexpected resource type: " + built.MimeType);
			}

			return target => {
				var source = DesignerCodeFile;
				var keys = images.Select(image => image.Key ?? "").ToList();
				var visualBasic = IsVisualBasicForm;
				var rewritten = visualBasic
					? ImageListSourceEditing.TryRewriteVisualBasic(target.SourceTexts[source], componentName, streamKey, keys, out var text, out var error)
					: ImageListSourceEditing.TryRewriteCSharp(target.SourceTexts[source], componentName, streamKey, keys, out text, out error);
				if (rewritten && (sizeChanged || colorDepthChanged))
					rewritten = visualBasic
						? ImageListSourceEditing.TryRewriteVisualBasicSettings(text, componentName, sizeChanged ? width : null, sizeChanged ? height : null,
							colorDepthChanged ? colorDepth : null, out text, out error)
						: ImageListSourceEditing.TryRewriteCSharpSettings(text, componentName, sizeChanged ? width : null, sizeChanged ? height : null,
							colorDepthChanged ? colorDepth : null, out text, out error);
				if (!rewritten)
					throw new InvalidOperationException(error);
				if (resource == null && images.Count > 0)
					resource = resourceStore.GetOrCreateNeutralResource();
				target.SourceTexts[source] = text;
				if (resource != null)
					target.ResourceBytes[resource] = built != null
						? resourceStore.CreateBinaryObjectEntry(resource, streamKey, built.Value)
						: resourceStore.RemoveBinaryObjectEntry(resource, streamKey);
			};
		}

		bool CanCreateRemoteResourceImage(DesignerPropertyInfo property) => property != null && String.IsNullOrEmpty(property.ResourceFileName)
			&& property.TypeName is "System.Drawing.Image" or "System.Drawing.Bitmap" or "System.Drawing.Icon";

		internal System.Threading.Tasks.Task RenameRemoteComponentAsync(string componentName, string newName)
		{
			if (componentName == newName) return System.Threading.Tasks.Task.CompletedTask;
			return ExecuteRemoteEditAsync(async () => {
				var control = remoteControl;
				// Before the call: the new state must find the selection under the new name.
				control.RenameSelection(componentName, newName);
				try {
					var state = await remoteClient.RenameAsync(remoteDocumentVersion, componentName, newName, System.Threading.CancellationToken.None);
					if (!state.Accepted) control.RenameSelection(newName, componentName);
					return state;
				} catch {
					control.RenameSelection(newName, componentName);
					throw;
				}
			});
		}

		internal async System.Threading.Tasks.Task SetRemoteEventAsync(string componentName, string eventName, string handlerName, bool show = true)
		{
			await ExecuteRemoteEditAsync(() => remoteClient.SetEventAsync(remoteDocumentVersion, componentName, eventName, handlerName,
				System.Threading.CancellationToken.None));
			// VS-style: after creating/binding a handler, open the primary source and jump to it.
			if (show && !String.IsNullOrEmpty(handlerName))
				JumpToHandler(handlerName);
		}

		/// <summary>Locates the handler method in the class of the form and jumps to
		/// it, opening/activating the code editor when needed.</summary>
		void JumpToHandler(string handlerName)
		{
			var formClass = HandlerDeclaration.FormClass(DesignerCodeFileDocument.Text, IsVisualBasicForm);
			if (formClass == null)
				return;
			// The designer file last: a form in one file has its handlers there.
			foreach (var source in SourceFiles.OrderBy(item => item.Key == DesignerCodeFile)) {
				var (line, column) = HandlerDeclaration.FindPlace(source.Value.Text, formClass, handlerName, IsVisualBasicForm);
				if (line == 0)
					continue;
				if (source.Key == primaryViewContent.PrimaryFile)
					ShowSourceCode(line, column);
				else
					SD.FileService.JumpToFilePosition(FileName.Create(source.Key.FileName), line, column);
				return;
			}
		}

		/// <summary>Direct RPC access to the smart-tag/verb pair for DevFlow - bypasses the
		/// chevron glyph and Ctrl+. keyboard shortcut entirely, since both require driving real OS
		/// mouse/keyboard input against a tiny/keyboard-focus-dependent target that proved
		/// unreliable to hit blindly via synthetic screen coordinates (see the 2026-09-05 TabControl
		/// technote entries). This gives tests and manual DevFlow sessions a direct way to exercise
		/// Add Tab/Remove Tab (and any other smart-tag/verb feature) without any of that.</summary>
		internal System.Threading.Tasks.Task<DesignerSmartTagActions> ListRemoteSmartTagActionsAsync(string componentName)
		{
			if (!IsRemoteDesignerLoaded)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
			return remoteClient.ListSmartTagActionsAsync(remoteDocumentVersion, componentName,
				System.Threading.CancellationToken.None);
		}

		internal System.Threading.Tasks.Task InvokeRemoteSmartTagMethodAsync(string componentName, int listIndex, int itemIndex)
		{
			if (!IsRemoteDesignerLoaded)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
			return ExecuteRemoteEditAsync(() => remoteClient.InvokeSmartTagMethodAsync(remoteDocumentVersion, componentName,
				listIndex, itemIndex, System.Threading.CancellationToken.None));
		}

		internal System.Threading.Tasks.Task<DesignerVerbs> ListRemoteVerbsAsync(string componentName)
		{
			if (!IsRemoteDesignerLoaded)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
			return remoteClient.ListVerbsAsync(remoteDocumentVersion, componentName,
				System.Threading.CancellationToken.None);
		}

		internal System.Threading.Tasks.Task InvokeRemoteVerbAsync(string componentName, int verbIndex)
		{
			if (!IsRemoteDesignerLoaded)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
			return ExecuteRemoteEditAsync(() => remoteClient.InvokeVerbAsync(remoteDocumentVersion, componentName,
				verbIndex, System.Threading.CancellationToken.None));
		}

		internal System.Threading.Tasks.Task AddRemoteControlAsync(string parentName, string controlType, string componentName, int x, int y)
		{
			if (!IsRemoteDesignerLoaded)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
			return ExecuteRemoteEditAsync(async () => {
				await AddMissingReferenceAsync(controlType);
				return await remoteClient.AddElementAsync(remoteDocumentVersion, parentName,
					new DesignerToolboxItemInfo { TypeName = controlType }, componentName, x, y, null,
					System.Threading.CancellationToken.None);
			});
		}

		/// <summary>Part of an edit that adds a control: if the control is of a project that this one does not refer to yet, it does from now on, as
		/// in Visual Studio, and the host gets the assembly.</summary>
		async System.Threading.Tasks.Task AddMissingReferenceAsync(string controlType)
		{
			var project = GetProjectForFile();
			if (FormsToolboxScopes.MissingReference(project, controlType) is not { } other) return;
			await new SDExtensibilityHost().UpdateWorkspaceAsync(
				[new ProjectChange(ProjectChangeKind.AddProjectReference, project.FileName.ToString(), other.FileName.ToString(), null)], System.Threading.CancellationToken.None);
			await UpdateRemoteCodeAsync();
		}

		internal System.Threading.Tasks.Task SetRemoteBoundsAsync(string componentName, int x, int y, int width, int height)
		{
			return ExecuteRemoteEditAsync(() => remoteClient.SetBoundsAsync(remoteDocumentVersion, componentName, x, y, width, height,
				System.Threading.CancellationToken.None));
		}

		internal System.Threading.Tasks.Task DeleteRemoteComponentAsync(string componentName)
		{
			return ExecuteRemoteEditAsync(() => remoteClient.DeleteElementsAsync(remoteDocumentVersion, new[] { componentName },
				System.Threading.CancellationToken.None));
		}

		internal System.Threading.Tasks.Task SetRemoteZOrderAsync(bool bringToFront)
		{
			if (!IsRemoteDesignerLoaded) return System.Threading.Tasks.Task.CompletedTask;
			var component = SelectedRemoteComponent();
			if (component == null || String.IsNullOrEmpty(component.Parent)) return System.Threading.Tasks.Task.CompletedTask;
			return ExecuteRemoteEditAsync(() => remoteClient.SetZOrderAsync(remoteDocumentVersion, component.Name, bringToFront,
				System.Threading.CancellationToken.None));
		}

		/// <summary>Last-resort route for a <see cref="CommandID"/> with no purpose-built RPC: hands
		/// it to the child designer's own <c>IMenuCommandService</c>.</summary>
		/// <remarks>
		/// This is what replaces the in-process fallback that <see cref="Host"/> can never satisfy
		/// (it returns null by design - the real IDesignerHost lives in the child process). Before
		/// this existed, every declared menu command needed its own RPC and its own branch in
		/// FormsDesignerCommand.Run, and anything without one silently did nothing - or, once
		/// the null Host was dereferenced, surfaced as an exception dialog.
		///
		/// Returns false rather than throwing when the child reports the command unroutable, so the
		/// caller can tell "this designer does not implement that" from a genuine RPC failure.
		/// </remarks>
		internal async System.Threading.Tasks.Task<bool> TryInvokeRemoteMenuCommandAsync(CommandID command)
		{
			if (!IsRemoteDesignerLoaded || command == null) return false;
			try {
				await ExecuteRemoteEditAsync(() => remoteClient.InvokeMenuCommandAsync(remoteDocumentVersion,
					command.Guid, command.ID, System.Threading.CancellationToken.None));
				return true;
			} catch (NotSupportedException exception) {
				AddInLog.Log.Debug("Forms designer: the child designer does not handle " + command + ": " + exception.Message);
				return false;
			}
		}

		internal async System.Threading.Tasks.Task<bool> TryExecuteRemoteLayoutAsync(CommandID command)
		{
			if (!IsRemoteDesignerLoaded) return false;
			var operation = LayoutOperations.Of(command);
			if (operation == null) return false;
			var candidates = remoteControl.SelectedComponentNames
				.Where(name => !remoteControl.IsLocked(name)
					&& remoteControl.State.Components.Any(item => item.Name == name && !String.IsNullOrEmpty(item.Parent))).ToArray();
			var primaryParent = candidates.Length == 0 ? null
				: remoteControl.State.Components.First(item => item.Name == candidates[0]).Parent;
			var names = candidates.Where(name => remoteControl.State.Components.First(item => item.Name == name).Parent == primaryParent).ToArray();
			if (names.Length == 0) return true;
			await ExecuteRemoteEditAsync(() => remoteClient.ApplyLayoutAsync(remoteDocumentVersion, operation, names, 0, 0,
				System.Threading.CancellationToken.None));
			return true;
		}

		internal void ToggleRemoteLock()
		{
			if (IsRemoteDesignerLoaded) remoteControl.ToggleSelectedLocked();
		}

		/// <summary>The current multi-selection's component names (first is primary).</summary>
		internal string[] RemoteSelectedComponentNames
			=> IsRemoteDesignerLoaded ? remoteControl.SelectedComponentNames : Array.Empty<string>();

		/// <summary>Sets the design-surface selection to the named components (multi-select).</summary>
		internal void SelectRemoteComponents(params string[] names)
		{
			if (IsRemoteDesignerLoaded) remoteControl.SelectComponents(names);
		}

		/// <summary>Synchronizes the shared Properties pad with the current remote selection.
		/// DevFlow selection actions need this after outline routing, which can otherwise leave a
		/// previously restored pad object visible until the next dispatcher turn.</summary>
		internal void RefreshRemotePropertyPad() => RefreshPropertyPadFromSelection();

		/// <summary>Moves the current multi-selection by (deltaX, deltaY) design units.</summary>
		internal async System.Threading.Tasks.Task<bool> TryNudgeRemoteSelectionAsync(int deltaX, int deltaY)
		{
			if (!IsRemoteDesignerLoaded || (deltaX == 0 && deltaY == 0))
				return false;
			await MoveRemoteSelectionAsync(deltaX, deltaY);
			return true;
		}

		System.Threading.Tasks.Task MoveRemoteSelectionAsync(int deltaX, int deltaY)
		{
			if ((deltaX == 0 && deltaY == 0) || remoteControl?.State == null) return System.Threading.Tasks.Task.CompletedTask;
			var state = remoteControl.State;
			var candidates = remoteControl.SelectedComponentNames
				.Where(name => !remoteControl.IsLocked(name))
				.Select(name => state.Components.FirstOrDefault(item => item.Name == name))
				.Where(item => item != null && item.IsControl && !String.IsNullOrEmpty(item.Parent)).ToArray();
			if (candidates.Length == 0) return System.Threading.Tasks.Task.CompletedTask;
			// The host moves a control whose container moves too only once.
			var names = candidates.Select(item => item.Name).ToArray();
			return ExecuteRemoteEditAsync(() => remoteClient.ApplyLayoutAsync(remoteDocumentVersion, "move", names, deltaX, deltaY,
				System.Threading.CancellationToken.None));
		}

		/// <summary>Runs one edit of the hosted document after the ones asked for before it, and shows what the host made of
		/// it. The task fails when the host refuses the edit, and is cancelled when the designer has been closed or reloaded.</summary>
		System.Threading.Tasks.Task<DesignerSessionState> ExecuteRemoteEditAsync(Func<System.Threading.Tasks.Task<DesignerSessionState>> edit)
			=> EditGroup.Run(async () => {
				var state = await edit();
				return state.Accepted ? state : throw new FormsDesignerLoadException(state.Diagnostics.Find(item => item.ResourceKey == "FormsDesigner.MissingPackage") is { } missing
					? String.Format(ResourceService.GetString(missing.ResourceKey), missing.Message) : state.Error);
			});

		/// <summary>One edit for all selected components.</summary>
		EditGroup<DesignerSessionState> EditGroup => editGroup ??= new(edits => RunRemoteEditAsync(() => ApplyRemoteEditAsync(edits)));
		EditGroup<DesignerSessionState> editGroup;

		IDisposable BeginEditGroup() => EditGroup.Begin();

		System.Threading.Tasks.Task<DesignerSessionState> RunRemoteEditAsync(Func<System.Threading.Tasks.Task<DesignerSessionState>> operation)
		{
			if (remoteOperations.PendingEdits == 0)
				failedRemoteEdit = null;
			remoteEditSequence++;
			var running = remoteOperations.Run(operation, isEdit: true);
			lastRemoteEdit = OutcomeOf(running);
			return running;
		}

		async System.Threading.Tasks.Task<DesignerSessionState> ApplyRemoteEditAsync(Func<System.Threading.Tasks.Task<DesignerSessionState>> edit)
		{
			EnsureRemoteDesignerLoaded();
			if (changedSources?.IsEnabled == true) {
				// The edit would write the old code over the new one.
				changedSources.Stop();
				LoadChangedSources();
				throw new FormsDesignerLoadException("The source changed while the designer applied an edit. The edit was not applied.");
			}
			var client = remoteClient;
			var control = remoteControl;
			var before = CaptureRemoteDocuments();
			var editorTexts = LiveSourceTexts();
			var state = await edit();
			EnsureStillShown(client, control);
			if (!state.Accepted)
				throw new FormsDesignerLoadException(state.Error);
			DesignerEditSet edits;
			try {
				edits = await client.FlushAsync(remoteDocumentVersion, System.Threading.CancellationToken.None);
				EnsureStillShown(client, control);
				if (edits.BaseVersion != remoteDocumentVersion)
					throw new InvalidOperationException("The WinForms designer host returned edits for a stale document version.");
				// Before the canvas shows the edit, which must not look accepted when its text cannot be taken.
				foreach (var source in edits.Files.Where(IsSource))
					EditedSource(source);
				foreach (var resource in ChangedResources(edits))
					EnsureResourceIsNotOwnedByAnotherEditor(resource.File);
				// The user kept the IDE while the host worked. Text typed meanwhile wins over the host's older text.
				if (!RemoteDocumentsUnchanged(CaptureRemoteDocuments(), before) || !LiveSourceTexts().SequenceEqual(editorTexts))
					throw new FormsDesignerLoadException("The source changed while the designer applied an edit. The edit was not applied.");
			} catch {
				// The host has the edit and the source has not: open the source again, so that both agree.
				if (IsStillShown(client, control) && client.IsAlive) {
					lastLoadedDocuments = null;
					LoadRemoteDesigner(force: true);
				}
				throw;
			}
			statusNote.Clear();
			remoteControl.Show(state);
			// Show replaces the component metadata, but keeps the existing selection and therefore
			// does not raise SelectionChanged. Refresh the proxy so Properties-pad descriptors see
			// the accepted state (in particular ShouldSerialize/Reset availability). Defer the
			// replacement until the PropertyGrid's current SetValue/ResetValue call returns; replacing
			// SelectedObject synchronously from inside that descriptor call can re-enter the grid.
			QueuePropertyPadRefresh();
			UpdateOutline(state);
			ApplyRemoteSourceEdits(edits);
			ApplyRemoteResourceEdits(edits);
			lastLoadedDocuments = CaptureRemoteDocuments();
			if (remoteHistory.Add(before, lastLoadedDocuments))
				MakeDirty();
			// So that nobody wonders about the many changed numbers.
			if (state.Diagnostics?.Find(item => item.ResourceKey == "FormsDesigner.Scaled") is { } scaling)
				statusNote.Show(String.Format(ResourceService.GetString(scaling.ResourceKey), scaling.Message));
			return state;
		}

		bool IsStillShown(FormsDesignerHostClient client, RemoteFormsDesignerControl control)
			=> !disposing && ReferenceEquals(remoteClient, client) && ReferenceEquals(remoteControl, control);

		/// <summary>An answer must not reach a designer that was closed, or that shows another session by now.</summary>
		void EnsureStillShown(FormsDesignerHostClient client, RemoteFormsDesignerControl control)
		{
			if (!IsStillShown(client, control))
				throw new OperationCanceledException("The WinForms designer was closed or reloaded before its host answered.");
		}

		/// <summary>The texts of the open source editors, which the user may change while the host works.</summary>
		List<string> LiveSourceTexts() => SourceFiles.Select(source => LiveEditor(source.Key)?.Document.Text).ToList();

		ITextEditor LiveEditor(OpenedFile file) => file == primaryViewContent.PrimaryFile
			? primaryViewContent.GetService<ITextEditor>()
			: file.CurrentView?.GetService<ITextEditor>();


		void EnsureRemoteDesignerLoaded()
		{
			if (!IsRemoteDesignerLoaded)
				throw new InvalidOperationException("The out-of-process WinForms designer is not loaded.");
		}

		/// <summary>By file and not by name: a file can get another name while the form is open.</summary>
		sealed class RemoteDocumentSet
		{
			public Dictionary<OpenedFile, string> SourceTexts { get; } = new();
			public Dictionary<OpenedFile, byte[]> ResourceBytes { get; } = new();
		}

		RemoteDocumentSet CaptureRemoteDocuments()
		{
			var result = new RemoteDocumentSet();
			foreach (var source in SourceFiles)
				result.SourceTexts.Add(source.Key, source.Value.Text);
			foreach (var resource in Files.Where(file => !sourceCodeStorage.ContainsFile(file)))
				result.ResourceBytes.Add(resource, ReadResourceBytes(resource));
			return result;
		}

		byte[] ReadResourceBytes(OpenedFile resource)
		{
			if (resourceStore.TryGetBytes(resource, out var bytes))
				return bytes;
			using var stream = resource.OpenRead();
			using var memory = new MemoryStream();
			stream.CopyTo(memory);
			return memory.ToArray();
		}

		void EnsureResourceIsNotOwnedByAnotherEditor(OpenedFile resource)
		{
			if (resource.CurrentView != null && !ReferenceEquals(resource.CurrentView, this))
				throw new InvalidOperationException("Cannot use a designer resource while it is open in another editor: " + resource.FileName);
		}

		/// <summary>Part of an operation of <see cref="remoteOperations"/>: puts <paramref name="documents"/> in place of the
		/// current ones, here and in the host.</summary>
		async System.Threading.Tasks.Task<DesignerSessionState> RestoreRemoteDocumentsAsync(RemoteDocumentSet documents)
		{
			var client = remoteClient;
			var control = remoteControl;
			var before = CaptureRemoteDocuments();
			RemoteDocumentSet applied = null;
			DesignerSessionState state;
			try {
				ApplyRemoteDocumentsLocally(documents);
				applied = CaptureRemoteDocuments();
				var snapshot = CreateRemoteSnapshot(++remoteDocumentVersion);
				state = await client.UpdateAsync(snapshot, System.Threading.CancellationToken.None);
				EnsureStillShown(client, control);
				if (!state.Accepted) throw new FormsDesignerLoadException(state.Error);
			} catch {
				// A rejected update has not changed the child. Restore the local source/resource
				// pair before letting the caller retain its original undo/redo stacks. A newer text
				// that was loaded meanwhile stays.
				if (IsStillShown(client, control) && (applied == null || RemoteDocumentsUnchanged(CaptureRemoteDocuments(), applied)))
					ApplyRemoteDocumentsLocally(before);
				throw;
			}
			// Once the child accepted, local source/resource state is authoritative. Keep
			// presentation refresh outside the rollback scope: a broken outline must not undo
			// documents after the child already applied the update.
			lastLoadedDocuments = applied;
			return state;
		}

		void ApplyRemoteDocumentsLocally(RemoteDocumentSet documents)
		{
			// Validate only resources whose bytes would actually change before editing source. A
			// snapshot-only .resx may be open in another editor without blocking a source-only undo.
			foreach (var resource in Files.Where(file => !sourceCodeStorage.ContainsFile(file)))
				if (documents.ResourceBytes.TryGetValue(resource, out var bytes)
					&& (!resourceStore.Contains(resource) || resourceStore.WouldRestoreChange(resource, bytes)))
					EnsureResourceIsNotOwnedByAnotherEditor(resource);
			// Neither setting a source document's text nor OpenedFile.SetData marks the file dirty, and
			// SaveInternal writes Form1.Designer.cs and a .resx only when they are dirty: an undo/redo
			// that changed them must say so, as ApplyRemoteSourceEdits does for host edits. Without it a
			// save after undo kept the undone text on disk unless something else happened to dirty it.
			var step = FindStep(file => documents.SourceTexts.GetValueOrDefault(file));
			foreach (var source in SourceFiles)
				if (documents.SourceTexts.TryGetValue(source.Key, out var text)
					&& !String.Equals(source.Value.Text, text, StringComparison.Ordinal))
					EditSource(source.Key, text, step);
			foreach (var resource in Files.Where(file => !sourceCodeStorage.ContainsFile(file)))
				if (documents.ResourceBytes.TryGetValue(resource, out var bytes)) {
					var changed = !resourceStore.Contains(resource) || resourceStore.WouldRestoreChange(resource, bytes);
					if (!resourceStore.Restore(resource, bytes)) resource.SetData(bytes);
					if (changed) resource.MakeDirty();
				}
		}
		
		public OpenedFile DesignerCodeFile {
			get { return this.sourceCodeStorage.DesignerCodeFile; }
		}
		
		public IDocument PrimaryFileDocument {
			get { return this.sourceCodeStorage[this.PrimaryFile]; }
		}
		
		public ITextSource PrimaryFileContent {
			get { return this.PrimaryFileDocument.CreateSnapshot(); }
		}
		
		public IDocument DesignerCodeFileDocument {
			get {
				if (this.sourceCodeStorage.DesignerCodeFile == null) {
					return null;
				} else {
					return this.sourceCodeStorage[this.sourceCodeStorage.DesignerCodeFile];
				}
			}
		}
		
		public string DesignerCodeFileContent {
			get { return this.DesignerCodeFileDocument.Text; }
			set { this.DesignerCodeFileDocument.Text = value; }
		}
		
		public IDocument GetDocumentForFile(OpenedFile file)
		{
			return this.sourceCodeStorage[file];
		}
		
		public IEnumerable<KeyValuePair<OpenedFile, IDocument>> SourceFiles {
			get { return this.sourceCodeStorage; }
		}
		
		protected DesignerSourceCodeStorage SourceCodeStorage {
			get { return this.sourceCodeStorage; }
		}
		
		public IViewContent PrimaryViewContent {
			get { return this.primaryViewContent; }
		}
		
		protected override string LoadErrorHeaderText {
			get { return StringParser.Parse("${res:ICSharpCode.SharpDevelop.FormDesigner.LoadErrorCheckSourceCodeForErrors}") + Environment.NewLine + Environment.NewLine; }
		}
		
		static bool Start(System.Threading.Tasks.Task operation)
		{
			ReportRemoteErrors(operation);
			return true;
		}

		// testable distinguishes this from the constructor the IDE creates the view with.
		FormsDesignerViewContent(IViewContent primaryViewContent, bool testable)
			: base()
			{
				remoteHistory = new(RemoteDocumentsUnchanged, (last, current) => RemoteDocumentsUnchanged(WithoutCode(last), WithoutCode(current)), WithTypedCode);
				CustomToolboxCatalog.SelectionsChanged += CustomToolboxSelectionsChanged;
				SharedToolbox.Instance.ItemInvoked += ToolboxItemInvoked;
				projectReloaded = MessageBus<ProjectReloadedMessageEventArgs>.Subscribe(OnProjectChanged);
				SD.BuildService.BuildFinished += OnBuildFinished;
				// The commands only start their operation: one asked for while another runs waits for it in the queue. An edit
				// under way counts for Undo and Redo, since it will have changed the history by then.
				commands.RegisterStandard(() => IsRemoteDesignerLoaded && (remoteHistory.CanUndo || remoteOperations.PendingEdits > 0), () => Start(UndoRemoteAsync()),
					() => IsRemoteDesignerLoaded && (remoteHistory.CanRedo || remoteOperations.PendingEdits > 0), () => Start(RedoRemoteAsync()),
					() => SelectedRemoteComponents().Count > 0, () => Start(DeleteRemoteComponentsAsync(SelectedRemoteComponents())));
				this.TabPageText = "${res:FormsDesigner.DesignTabPages.DesignTabPage}";
			
			this.primaryViewContent = primaryViewContent;
			
			this.sourceCodeStorage = new DesignerSourceCodeStorage();
			this.resourceStore = new ResourceStore(this);
			
			SD.FileService.FileRemoving += this.FileServiceFileRemoving;
		}
		
		/// <summary>The design tab beside <paramref name="primaryViewContent"/>, the form's source (the designers'
		/// <c>Designer.View</c>).</summary>
		public FormsDesignerViewContent(IViewContent primaryViewContent)
			: this(primaryViewContent, primaryViewContent.PrimaryFileName.HasExtension(".vb") ? new VbDesignerLoaderProvider() : new CSharpDesignerLoaderProvider())
		{
		}

		public FormsDesignerViewContent(IViewContent primaryViewContent, IDesignerLoaderProvider loaderProvider)
			: this(primaryViewContent, testable: false)
		{
			if (loaderProvider == null)
				throw new ArgumentNullException("loaderProvider");
			
			this.loaderProvider = loaderProvider;
			
			this.Files.Add(this.primaryViewContent.PrimaryFile);
		}
		
		/// <summary>
		/// This constructor allows running in unit test mode with a mock file.
		/// </summary>
		public FormsDesignerViewContent(IViewContent primaryViewContent, OpenedFile mockFile)
			: this(primaryViewContent, testable: true)
		{
			this.sourceCodeStorage.AddFile(mockFile, Encoding.UTF8);
			this.sourceCodeStorage.DesignerCodeFile = mockFile;
			this.Files.Add(primaryViewContent.PrimaryFile);
		}
		
		bool inMasterLoadOperation;
		
		protected override void LoadInternal(OpenedFile file, System.IO.Stream stream)
		{
			AddInLog.Log.Debug("Forms designer: Load " + file.FileName + "; inMasterLoadOperation=" + this.inMasterLoadOperation);
			
			if (inMasterLoadOperation) {
				
				if (this.sourceCodeStorage.ContainsFile(file)) {
					AddInLog.Log.Debug("Forms designer: Loading " + file.FileName + " in source code storage");
					this.sourceCodeStorage.LoadFile(file, stream);
				} else {
					AddInLog.Log.Debug("Forms designer: Loading " + file.FileName + " in resource store");
					this.resourceStore.Load(file, stream);
				}
				
			} else if (file == this.PrimaryFile || this.sourceCodeStorage.ContainsFile(file)) {

				// Deciding whether a reload is actually needed (vs. reusing the live session)
				// requires the NEW source text first - LoadRemoteDesigner() below makes that call
				// itself once sourceCodeStorage has the fresh content, instead of unconditionally
				// tearing the designer down here before we even know whether anything changed.
				this.inMasterLoadOperation = true;
				
				try {
					
					this.sourceCodeStorage.LoadFile(file, stream);
					
					AddInLog.Log.Debug("Forms designer: Determining designer source files for " + file.FileName);
					OpenedFile newDesignerCodeFile;
					IReadOnlyList<OpenedFile> sourceFiles = loaderProvider.GetSourceFiles(this, out newDesignerCodeFile);
					if (sourceFiles == null || newDesignerCodeFile == null) {
						throw new FormsDesignerLoadException("The designer source files could not be determined.");
					}
					
					// Unload all source files from the view which are no longer in the returned collection
					foreach (OpenedFile f in this.Files.Except(sourceFiles).ToArray()) {
						// Ensure that we only unload source files, but not resource files.
						if (this.sourceCodeStorage.ContainsFile(f)) {
							AddInLog.Log.Debug("Forms designer: Unloading file '" + f.FileName + "' because it no longer belongs to the designed form");
							this.Files.Remove(f);
							this.sourceCodeStorage.RemoveFile(f);
							f.ReloadedFromDisk -= OnSourceReloaded;
						}
					}
					
					// Load all files which are new in the returned collection
					foreach (OpenedFile f in sourceFiles.Except(this.Files).ToArray()) {
						this.sourceCodeStorage.AddFile(f);
						this.Files.Add(f);
						f.ReloadedFromDisk += OnSourceReloaded;
						// The remote snapshot is created immediately below. Merely registering a
						// companion Foo.Designer.cs leaves its document empty until the normal
						// OpenedFile load pass reaches it, so the first child-host request cannot
						// find InitializeComponent. Populate every newly discovered source file
						// now; OpenRead also preserves an in-memory OpenedFile payload when one
						// exists.
						LoadSource(f);
					}
					
					this.sourceCodeStorage.DesignerCodeFile = newDesignerCodeFile;
					// Resource editor capability must be based on an explicit, existing IDE-owned
					// resource file. Registering it here makes it part of the child snapshot without
					// creating files or granting the child any write authority.
					this.resourceStore.RegisterExistingNeutralResource();
					
					this.LoadRemoteDesigner();
					
				} finally {
					this.inMasterLoadOperation = false;
				}
				
			} else {
				
				// Loading a resource file
				
				// A design view beside the code meets its resource file here when it becomes active for the first time. Nothing
				// is new then, and loading the design again would drop an edit that the host is still working on.
				if (this.IsRemoteDesignerLoaded) {
					using var content = new MemoryStream();
					stream.CopyTo(content);
					if (this.resourceStore.IsUnchanged(file, content.ToArray()))
						return;
					stream = new MemoryStream(content.ToArray());
				}

				bool mustReload;
				if (this.IsRemoteDesignerLoaded) {
					AddInLog.Log.Debug("Forms designer: Reloading designer because of LoadInternal on resource file");
					this.UnloadRemoteDesigner();
					mustReload = true;
					this.inMasterLoadOperation = true;
				} else {
					mustReload = false;
				}
				
				try {
					AddInLog.Log.Debug("Forms designer: Loading " + file.FileName + " in resource store");
					this.resourceStore.Load(file, stream);
					if (mustReload) {
						this.LoadRemoteDesigner();
					}
				} finally {
					this.inMasterLoadOperation = false;
				}
				
			}
		}
		
		/// <summary>Gets the text of a file as it is now. An editor of its own has the text of its user, which is not in the file yet.</summary>
		void LoadSource(OpenedFile file)
		{
			using (var stream = file.OpenRead())
				sourceCodeStorage.LoadFile(file, stream);
			if (file.CurrentView != this && LiveEditor(file)?.Document.Text is { } text)
				sourceCodeStorage[file].Text = text;
		}

		// Another program changed Form1.Designer.cs. No view owns it before the design was ever active, so nobody has loaded it.
		void OnSourceReloaded(object sender, EventArgs e)
		{
			if (((OpenedFile)sender).CurrentView == this) return;
			if (changedSources == null) {
				changedSources = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
				changedSources.Tick += (_, _) => {
					changedSources.Stop();
					LoadChangedSources();
				};
			}
			changedSources.Stop();
			changedSources.Start();
		}

		/// <summary>Runs while files that changed outside wait to be loaded together: git or a tool often writes several, or one in steps.</summary>
		System.Windows.Threading.DispatcherTimer changedSources;

		/// <summary>What the last load could not show, for example code with a syntax error; null when it went well.</summary>
		RemoteDocumentSet failedDocuments;

		void ShowLoadFailure(DesignerCanvas canvas, RemoteDocumentSet documents, string status)
		{
			failedDocuments = documents;
			(canvas as RemoteFormsDesignerControl)?.ShowOutdated();
			propertyContainer.Clear();
			canvas.SetLoading(false);
			canvas.ShowStatusBar = true;
			canvas.StatusText = status;
		}

		/// <summary>
		/// Form1.Designer.cs can be changed in an editor of its own, also by unsaved text that is restored at the start. A design beside
		/// the code is on the screen again without becoming the active view, which would load the file.
		/// </summary>
		void LoadChangedSources()
		{
			if (disposing || !IsRemoteDesignerLoaded && failedDocuments == null && inFlightDocuments == null || UserContent is not System.Windows.UIElement { IsVisible: true }) return;
			try {
				// With a view that is not a text editor the file would give its old text from the disk.
				foreach (var file in SourceFiles.Select(source => source.Key)
					.Where(file => file != PrimaryFile && file.CurrentView != this && (file.CurrentView == null || LiveEditor(file) != null)).ToArray())
					LoadSource(file);
				if (failedDocuments == null || !RemoteDocumentsUnchanged(CaptureRemoteDocuments(), failedDocuments))
					LoadRemoteDesigner();
			} catch (Exception exception) {
				AddInLog.Log.Error("Forms designer: showing the design with the changed files failed", exception);
			}
		}

		protected override void SaveInternal(OpenedFile file, System.IO.Stream stream)
		{
			AddInLog.Log.Debug("Forms designer: Save " + file.FileName);
			if (hasUnmergedChanges) {
				this.MergeFormChanges();
			}
			if (this.sourceCodeStorage.ContainsFile(file)) {
				this.sourceCodeStorage.SaveFile(file, stream);
			} else {
				this.resourceStore.Save(file, stream);
			}
			// OpenedFile asks for the text of the file as well when another view of it, like the code, is to be shown. Then nothing goes to
			// disk, or a build could meet the designer's half of an event without its handler. The code has to know that half, though.
			if (file == PrimaryFile && stream is not FileStream) {
				if (DesignerCodeFile != null && DesignerCodeFile != file && DesignerCodeFile.IsDirty)
					SD.ParserService.ParseAsync(DesignerCodeFile.FileName, DesignerCodeFileDocument.CreateSnapshot()).FireAndForget();
			} else if (file == PrimaryFile) {
				if (remoteControl != null && DesignerCodeFile != null
					&& DesignerCodeFile != file && DesignerCodeFile.IsDirty)
					DesignerCodeFile.SaveToDisk();
				// A resource-image edit belongs to the same user command as its designer source
				// snapshot. Saving the primary form must therefore also persist every dirty
				// registered .resx; otherwise only an explicit second save of an invisible file
				// reaches disk.
				foreach (var resource in Files.Where(item => resourceStore.Contains(item) && item.IsDirty))
					resource.SaveToDisk();
			}
		}
		
		internal void AddResourceFile(OpenedFile file)
		{
			this.Files.Add(file);
		}
		
		IProject GetProjectForFile()
		{
			return SD.ProjectService.FindProjectContainingFile(this.DesignerCodeFile.FileName);
		}

		FormsDesignerBackend GetProjectBackend()
		{
			var project = GetProjectForFile() as MSBuildBasedProject;
			var useMicrosoftDesktopRuntime = project?.GetEvaluatedProperty("UseMicrosoftDesktopRuntime");
			// A LibreWinForms project identifies itself through its SDK and is LibreWinForms even with a
			// "-windows" TFM, which the TFM rule alone would otherwise hand to Microsoft WinForms.
			if (String.IsNullOrEmpty(useMicrosoftDesktopRuntime)
			    && project != null && FormsDesignerHostClient.UsesLibreWinFormsSdk(project.GetEvaluatedProperty))
				useMicrosoftDesktopRuntime = "false";
			return FormsDesignerHostClient.ResolveBackend(
				useMicrosoftDesktopRuntime, "",
				ProjectTargetFrameworkService.GetActiveTargetFramework(project));
		}

		/// <summary>The OpenAvalon version of the project when it is too new to be designed, otherwise null.</summary>
		string GetNewerVersion(FormsDesignerBackend backend) => backend == FormsDesignerBackend.MicrosoftWinForms ? null
			: OpenAvalonVersion.NewerThanTheIde(GetProjectForFile() is MSBuildBasedProject project ? project.GetEvaluatedProperty : null);

		
		bool hasUnmergedChanges;
		
		void MakeDirty()
		{
			hasUnmergedChanges = true;
			this.DesignerCodeFile.MakeDirty();
			this.resourceStore.MarkResourceFilesAsDirty();
			System.Windows.Input.CommandManager.InvalidateRequerySuggested();
		}
		
		readonly PropertyContainer propertyContainer = new PropertyContainer();

		public PropertyContainer PropertyContainer {
			get {
				return propertyContainer;
			}
		}

		public void ShowHelp()
		{
			// The in-process IDesignerHost has been removed; context help for the WinForms
			// designer is handled inside the out-of-process host.
		}

		static bool RemoteDocumentsUnchanged(RemoteDocumentSet current, RemoteDocumentSet previous)
		{
			if (previous == null || current.SourceTexts.Count != previous.SourceTexts.Count
				|| current.ResourceBytes.Count != previous.ResourceBytes.Count)
				return false;
			foreach (var pair in current.SourceTexts) {
				if (!previous.SourceTexts.TryGetValue(pair.Key, out var text) || !String.Equals(text, pair.Value, StringComparison.Ordinal))
					return false;
			}
			foreach (var pair in current.ResourceBytes) {
				if (!previous.ResourceBytes.TryGetValue(pair.Key, out var bytes) || !pair.Value.SequenceEqual(bytes))
					return false;
			}
			return true;
		}

		/// <summary>
		/// Starts (or reuses) the out-of-process WinForms design session. Never blocks the
		/// dispatcher: if a live session already exists and the host has these documents, this returns
		/// immediately without any RPC, and a change of the code alone, or a build, goes to the live session
		/// (<see cref="UpdateRemoteCodeAsync"/>); otherwise it shows the
		/// shared "please wait" chrome (<see cref="DesignerCanvas.SetLoading"/>) and kicks
		/// off the acquire+open round-trip in the background, applying the result only if this is
		/// still the most recent load request when it completes. See
		/// doc/technotes/designer-common.md's Design-tab-activation convention.
		/// </summary>
		void LoadRemoteDesigner(bool force = false)
		{
			var backend = GetProjectBackend();
			var currentTexts = CaptureRemoteDocuments();
			var newerVersion = GetNewerVersion(backend);
			bool sameBackend = shownBackend == backend && shownNewerVersion == newerVersion;
			remoteHistory.Meet(currentTexts);
			if (!force && sameBackend && IsRemoteDesignerLoaded && !projectChangedSinceLoad && RemoteDocumentsUnchanged(currentTexts, lastLoadedDocuments)) {
				base.UserContent = remoteControl;
				return;
			}
			// The host is at work for the session that is still shown: let it finish, or its answer would be lost.
			if (IsRemoteDesignerLoaded && remoteOperations.Pending > 0) {
				loadWhenIdle = true;
				forceLoadWhenIdle |= force;
				return;
			}
			if (inFlightDocuments != null && sameBackend && RemoteDocumentsUnchanged(currentTexts, inFlightDocuments))
				return;
			if (!force && sameBackend && IsRemoteDesignerLoaded && RemoteDocumentsUnchanged(WithoutCode(currentTexts), WithoutCode(lastLoadedDocuments))) {
				base.UserContent = remoteControl;
				ReportRemoteErrors(remoteOperations.Run(UpdateRemoteCodeAsync, isEdit: false));
				return;
			}
			projectChangedSinceLoad = false;
			if (!sameBackend) {
				if (shownBackend != null) {
					UnloadRemoteDesigner();
					propertyContainer.Clear();
				}
				shownBackend = backend;
				shownNewerVersion = newerVersion;
			}

			var myGeneration = ++loadGeneration;
			StartNewRemoteOperations();
			inFlightDocuments = currentTexts;
			failedDocuments = null;
			// Keep showing the last-rendered canvas (dimmed by the loading overlay) across a
			// reload when one already exists; only fall back to a bare placeholder on this view's
			// very first load.
			DesignerCanvas canvas = remoteControl;
			if (canvas == null) {
				canvas = new DesignerCanvas();
				base.UserContent = canvas;
			}
			// Name the backend on the toolbar before the host starts, so it is shown whether the
			// host then loads, fails, or is not deployed/supported on this OS.
			canvas.BackendName = FormsDesignerHostClient.GetBackendName(backend);
			if (newerVersion != null) {
				inFlightDocuments = null;
				canvas.ShowUnavailable(OpenAvalonVersion.UpdateMessage(newerVersion));
				return;
			}
			canvas.SetLoading(true, String.Format(DesignerText.Get("Designer.Host.Starting", "Starting {0} design host…"), FormsDesignerHostClient.GetBackendName(backend)));

			var oldClient = remoteClient;
			remoteClient = null;
			// Built here, synchronously, on the dispatcher: it reads AvalonEdit documents, which
			// (like every WPF DependencyObject) can only be touched from the thread that owns
			// them - the async continuation below resumes on a thread-pool thread
			// (ConfigureAwait(false)), so it must not read dispatcher-affine state itself.
			var snapshot = CreateRemoteSnapshot(++remoteDocumentVersion);
			FormsProjectToolbox.AddProjectControls(snapshot);
			// Cleared when the attempt is over by any route - applied, failed, superseded, or faulted outside its
			// own handlers - and only if it is still this attempt's record: a stale entry would park every later
			// Load of the same text behind a load that will never finish.
			_ = LoadRemoteDesignerAsync(myGeneration, currentTexts, snapshot, canvas, oldClient, backend)
				.ContinueWith(_ => SD.MainThread.InvokeAsyncAndForget(() => {
					if (ReferenceEquals(inFlightDocuments, currentTexts)) {
						inFlightDocuments = null;
						if (pendingCustomToolboxRefresh) {
							pendingCustomToolboxRefresh = false;
							LoadRemoteDesigner(force: true);
						}
					}
				}), System.Threading.Tasks.TaskScheduler.Default);
		}

		/// <summary>The documents that the designer shows: all but the source files without InitializeComponent.</summary>
		RemoteDocumentSet WithoutCode(RemoteDocumentSet documents)
		{
			if (documents == null) return null;
			var result = new RemoteDocumentSet();
			foreach (var pair in documents.SourceTexts)
				result.SourceTexts.Add(pair.Key, pair.Key == DesignerCodeFile ? pair.Value : "");
			foreach (var pair in documents.ResourceBytes)
				result.ResourceBytes.Add(pair.Key, pair.Value);
			return result;
		}

		/// <summary>The documents of an undo or redo step with the code that the user typed since. A step back that made a handler leaves the
		/// method in the code. One that changed the code otherwise, such as a new name of a control, is no longer possible.</summary>
		RemoteDocumentSet WithTypedCode(RemoteDocumentSet documents, RemoteDocumentSet from, RemoteDocumentSet current, bool back)
		{
			var result = new RemoteDocumentSet();
			foreach (var (file, text) in documents.SourceTexts) {
				if (file == DesignerCodeFile) {
					result.SourceTexts.Add(file, text);
					continue;
				}
				if (!from.SourceTexts.TryGetValue(file, out var other) || !current.SourceTexts.TryGetValue(file, out var typed)
					|| text != other && !(back && EditHistory<RemoteDocumentSet>.OnlyAdds(text, other)))
					return null;
				result.SourceTexts.Add(file, typed);
			}
			foreach (var (file, bytes) in documents.ResourceBytes)
				result.ResourceBytes.Add(file, bytes);
			return result;
		}

		/// <summary>Part of an operation of <see cref="remoteOperations"/>: gives the host the code as it is now. The host keeps its
		/// surface unless the class of the form or an assembly changed.</summary>
		async System.Threading.Tasks.Task<DesignerSessionState> UpdateRemoteCodeAsync()
		{
			var client = remoteClient;
			var control = remoteControl;
			try {
				var documents = CaptureRemoteDocuments();
				projectChangedSinceLoad = false;
				var snapshot = CreateRemoteSnapshot(++remoteDocumentVersion);
				FormsProjectToolbox.AddProjectControls(snapshot);
				var state = await client.UpdateAsync(snapshot, System.Threading.CancellationToken.None);
				EnsureStillShown(client, control);
				if (!state.Accepted) throw new FormsDesignerLoadException(state.Error);
				lastLoadedDocuments = documents;
				remoteControl.Show(state);
				QueuePropertyPadRefresh();
				UpdateOutline(state);
				return state;
			} catch (Exception exception) when (exception is not OperationCanceledException && IsStillShown(client, control)) {
				// The load shows its own error, if it fails too.
				AddInLog.Log.Warn("Forms designer: the design is loaded again, as its session did not take the changed code: " + exception.Message);
				lastLoadedDocuments = null;
				LoadRemoteDesigner(force: true);
				return RemoteDesignerState;
			}
		}

		// A build or another project file can change what a form of the same source shows.
		bool projectChangedSinceLoad;
		readonly IDisposable projectReloaded;
		// The backend of the last load; null before the first one.
		FormsDesignerBackend? shownBackend;
		string shownNewerVersion;

		/// <summary>The host goes on with the old name and its edits find their file (<see cref="hostFiles"/>). It gets the new one when the
		/// design is activated next: the file can be in another project now.</summary>
		protected override void OnFileNameChanged(OpenedFile file)
		{
			base.OnFileNameChanged(file);
			projectChangedSinceLoad = true;
		}

		// Later, when the other listeners know the new project, too.
		void OnProjectChanged(object sender, EventArgs e) => SD.MainThread.InvokeAsyncAndForget(() => {
			projectChangedSinceLoad = true;
			ReloadForOtherBackend();
		});

		// The design can use what the build has brought, such as a package that was added. A design that is not on the screen does it when
		// it is shown again.
		void OnBuildFinished(object sender, EventArgs e)
		{
			OnProjectChanged(sender, e);
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (disposing || !IsRemoteDesignerLoaded || !remoteControl.IsVisible || GetProjectForFile() == null) return;
				try {
					LoadRemoteDesigner();
				} catch (Exception exception) {
					AddInLog.Log.Error("Forms designer: showing the design with the new build failed", exception);
				}
			});
		}

		/// <summary>Loads the design again when the project uses another Windows Forms than at the last load. Every edit is in the
		/// documents already, so none is lost.</summary>
		void ReloadForOtherBackend()
		{
			if (disposing || shownBackend == null || GetProjectForFile() == null) return;
			var backend = GetProjectBackend();
			if (backend == shownBackend && GetNewerVersion(backend) == shownNewerVersion) return;
			try {
				LoadRemoteDesigner();
			} catch (Exception exception) {
				AddInLog.Log.Error("Forms designer: loading the design again for the changed project failed", exception);
			}
		}

		/// <summary>Leaves the operations of the previous session behind: they end by themselves and their answers are dropped.</summary>
		void StartNewRemoteOperations()
		{
			remoteOperations.BecameIdle -= RemoteOperationsBecameIdle;
			remoteOperations = new DesignerOperationQueue();
			pendingPropertyValues.Clear();
			remoteOperations.BecameIdle += RemoteOperationsBecameIdle;
			loadWhenIdle = forceLoadWhenIdle = false;
			remoteControl?.DropSelectionFrame();
		}

		void RemoteOperationsBecameIdle(object sender, EventArgs e)
		{
			if (!loadWhenIdle || disposing) return;
			var force = forceLoadWhenIdle;
			loadWhenIdle = forceLoadWhenIdle = false;
			// After the operation's own answer has been dealt with.
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (!disposing) LoadRemoteDesigner(force);
			});
		}

		void CustomToolboxSelectionsChanged()
		{
			// Saving the chooser must make its newly visible rows usable in every already-open
			// design session. A forced snapshot update rebuilds the child collectible context with
			// ToolboxAssemblyPaths; normal unchanged-source activation intentionally skips it.
			if (disposing) return;
			if (inFlightDocuments != null) {
				pendingCustomToolboxRefresh = true;
				return;
			}
			if (IsRemoteDesignerLoaded)
				LoadRemoteDesigner(force: true);
		}

		async System.Threading.Tasks.Task LoadRemoteDesignerAsync(long generation, RemoteDocumentSet documents,
			DesignerDocumentSnapshot snapshot, DesignerCanvas loadingCanvas, FormsDesignerHostClient oldClient,
			FormsDesignerBackend backend)
		{
			oldClient?.Dispose();
			// The project's backend is fixed by ResolveBackend (TFM/property), never substituted
			// for a different one: a Microsoft WinForms project opened on macOS keeps the Microsoft
			// backend, whose child host is simply not deployed there. Say so plainly instead of
			// silently designing with LibreWinForms (the old behavior) or surfacing the
			// ArgumentNullException a null host path would produce from AcquireSharedAsync.
			// Microsoft WinForms runs only on Windows. Its host may still be deployed beside the
			// add-in on another OS, so check the OS itself rather than letting the child start and die
			// on the missing Microsoft.WindowsDesktop.App framework.
			if (backend == FormsDesignerBackend.MicrosoftWinForms && !OperatingSystem.IsWindows()) {
				SD.MainThread.InvokeAsyncAndForget(() => {
					if (generation != loadGeneration || disposing) return;
					loadingCanvas.ShowUnavailable(DesignerCanvas.UnsupportedOnThisOSMessage("Microsoft WinForms", "OpenAvalon"));
				});
				return;
			}
			var childDll = FormsDesignerHostClient.LocateChildDll(backend);
			if (String.IsNullOrEmpty(childDll)) {
				var backendName = FormsDesignerHostClient.GetBackendName(backend);
				SD.MainThread.InvokeAsyncAndForget(() => {
					if (generation != loadGeneration || disposing) return;
					loadingCanvas.SetLoading(false);
					loadingCanvas.ShowStatusBar = true;
					loadingCanvas.StatusText = String.Format(DesignerText.Get("Designer.Host.NotDeployed", "{0} design host is not deployed on this platform."), backendName);
				});
				return;
			}
			FormsDesignerHostClient client;
			DesignerSessionState state;
			try {
				var loadingTimeout = TimeSpan.FromSeconds(Gui.OptionPanels.FormsDesignerOptions.LoadingTimeoutSeconds);
				client = await FormsDesignerHostClient.AcquireSharedAsync("", "", System.Threading.CancellationToken.None,
					childDll, loadingTimeout).ConfigureAwait(false);
				state = await client.OpenAsync(snapshot, System.Threading.CancellationToken.None).ConfigureAwait(false);
			} catch (Exception exception) {
				SD.MainThread.InvokeAsyncAndForget(() => {
					if (generation != loadGeneration || disposing) return;
					AddInLog.Log.Error(exception.Message, exception);
					// The canvas shows only the first line; the Output pad keeps the full exception (type, message
					// and stack) so a failed load can be diagnosed without the log file.
					OutputChannel.WriteResource("WinForms", "Output.WinForms.HostFailed", "Design host failed to start for {0}: {1}", PrimaryFile.FileName, exception);
					ShowLoadFailure(loadingCanvas, documents, string.Format(ResourceService.GetString("FormsDesigner.DesignerStartupFailed"), exception.Message));
				});
				return;
			}

			SD.MainThread.InvokeAsyncAndForget(() => {
				if (generation != loadGeneration || disposing) {
					// A newer load (or the file/view closing) superseded this one while the
					// out-of-process handshake was still in flight - discard the result.
					client.Dispose();
					return;
				}
				if (!state.Accepted) {
					// Not "opened": the host answered but rejected the document, and says why.
					OutputChannel.WriteResource("WinForms", "Output.WinForms.HostRejected", "Design host rejected {0}: {1}", PrimaryFile.FileName, state.Error);
					client.Dispose();
					ShowLoadFailure(loadingCanvas, documents, string.Format(ResourceService.GetString("FormsDesigner.LoadDesignerFailed"), state.Error));
					return;
				}
				OutputChannel.WriteResource("WinForms", "Output.WinForms.HostOpened", "Design host opened for {0}", PrimaryFile.FileName);
				remoteClient = client;
				remoteClient.HostExited += RemoteHostExited;
				remoteClient.Recovered += RemoteHostRecovered;
				remoteControl = new RemoteFormsDesignerControl(remoteClient, FormsDesignerHostClient.GetBackendName(backend));
				remoteControl.ToolboxDrop += RemoteToolboxDrop;
				remoteControl.ViewCodeRequested += (_, _) => ShowSourceCode();
				remoteControl.BoundsChanged += RemoteBoundsChanged;
				remoteControl.TableLayoutTrackResizeRequested += (sender, e) => {
					try { ResizeRemoteTableLayoutTrack(e.ComponentName, e.IsRow, e.Index, e.Size); }
					catch (Exception exception) { AddInLog.Log.Error(exception.Message, exception); SD.MessageService.ShowError(exception.Message); }
					finally { remoteControl?.UpdateTableLayoutGuides(); }
				};
				remoteControl.SelectionMoveRequested += (sender, e) => {
					ReportRemoteErrors(MoveRemoteSelectionAsync(e.DeltaX, e.DeltaY));
				};
				remoteControl.MoveToContainerRequested += (sender, e) => {
					ReportRemoteErrors(ExecuteRemoteEditAsync(() => remoteClient.MoveToContainerAsync(remoteDocumentVersion, e.ComponentNames, e.ContainerName, e.DeltaX, e.DeltaY,
						System.Threading.CancellationToken.None, e.Mouse)));
				};
				remoteControl.ReorderRequested += (sender, e) => {
					ReportRemoteErrors(ExecuteRemoteEditAsync(() => remoteClient.ReorderToolStripItemAsync(remoteDocumentVersion, e.ComponentName, e.TargetIndex,
						System.Threading.CancellationToken.None)));
				};
				remoteControl.RenameRequested += (sender, e) => {
					if (TakesTypedText(sender))
						ReportRemoteErrors(RenameRemoteComponentAsync(e.ComponentName, e.NewName));
				};
				remoteControl.DeleteRequested += RemoteDeleteRequested;
				remoteControl.DefaultEventRequested += RemoteDefaultEventRequested;
				remoteControl.IsVisibleChanged += (_, e) => {
					statusNote.Clear();
					// A popup is a window of its own: it would outlive its document.
					CloseActiveDesignerPopup();
					if (e.NewValue is true)
						SD.MainThread.InvokeAsyncAndForget(LoadChangedSources);
				};
				remoteControl.SelectionChanged += RemoteSelectionChanged;
				remoteControl.StateShown += RemoteStateShown;
				var shownControl = remoteControl;
				_ = new SharpZoom(shownControl, (scale, editScale) => RedrawAsync(shownControl, scale, editScale));
				remoteControl.RestartRequested += RemoteRestartRequested;
				remoteControl.SmartTagRequested += RemoteSmartTagRequested;
				remoteControl.CloseTaskBox = () => {
					if (activeDesignerPopup?.IsOpen != true) return false;
					CloseActiveDesignerPopup();
					return true;
				};
				remoteControl.ContextMenuRequested += RemoteContextMenuRequested;
				remoteControl.TrayContextMenuRequested += RemoteTrayContextMenuRequested;
				BindHostedViewCommands(remoteControl);
				remoteControl.ToolStripInsertRequested += RemoteToolStripInsertRequested;
				remoteControl.ToolStripTypeHereCommitted += RemoteToolStripTypeHereCommitted;
				remoteControl.ItemTextCommitted += (sender, e) => {
					if (TakesTypedText(sender))
						SetRemoteProperty(e.ComponentName, "Text", e.NewName);
				};
				outline.SelectionCommitted += OnOutlineSelectionCommitted;
				outline.CommandTarget = () => remoteControl;
				remoteControl.Show(state);
				UpdateOutline(state);
				base.UserContent = remoteControl;
				hasUnmergedChanges = false;
				lastLoadedDocuments = documents;
			});
		}

		// Designing a form deliberately does NOT bring the Outline pad to front any more: opening a
		// view is not a request to rearrange the user's pad layout. The outline is still kept up to
		// date (UpdateOutline); the user opens the pad when they want it.

		// WinForms rows use the WinForms Toolbox icons (Type is the full CLR name), like Visual
		// Studio's WinForms Document Outline; a type without one (a custom control) gets the VS glyph.
		readonly DocumentOutlineControl outline = new DocumentOutlineControl {
			IconSelector = node => WinFormsToolboxIconProvider.GetImageSource(node.Type) ?? DesignerTypeIcons.GetIcon(node)
		};
		readonly DesignerSelectionController shellSelection = new DesignerSelectionController();

		public object OutlineContent {
			get { return outline; }
		}

		void OnOutlineSelectionCommitted(object sender, EventArgs e)
		{
			// Outline -> design surface: the surface owns selection; route the pick through the
			// same single-selection path as a surface click.
			if (outline.SelectedNode is { } node && remoteControl != null) {
				shellSelection.Select(node.Id);
				remoteControl.SelectComponent(node.Id);
			}
		}

		/// <summary>Rebuilds the Document Outline from the protocol's element tree. Falls back
		/// to building the tree from the flat component list when the child did not report one
		/// (older host binaries).</summary>
		void UpdateOutline(DesignerSessionState state)
		{
			var root = state.Tree ?? BuildOutlineTree(state.Components);
			shellSelection.UpdateTree(root);
			outline.SetRoots(shellSelection.Roots);
		}

		static DesignerElementNode BuildOutlineTree(List<DesignerComponentInfo> components)
		{
			var byName = components.ToDictionary(item => item.Name, StringComparer.Ordinal);
			var root = components.FirstOrDefault(item => String.IsNullOrEmpty(item.Parent));
			if (root == null)
				return null;
			return BuildOutlineNode(root, byName);
		}

		static DesignerElementNode BuildOutlineNode(DesignerComponentInfo component, Dictionary<string, DesignerComponentInfo> byName)
		{
			return new DesignerElementNode {
				Id = component.Name,
				Name = component.Name,
				Type = component.Type,
				X = component.X,
				Y = component.Y,
				Width = component.Width,
				Height = component.Height,
				IsDesignable = true,
				Children = byName.Values
					.Where(item => item.Parent == component.Name)
					.Select(item => BuildOutlineNode(item, byName))
					.ToList()
			};
		}

		DesignerDocumentSnapshot CreateRemoteSnapshot(long version)
		{
			var project = GetProjectForFile();
			var snapshot = new DesignerDocumentSnapshot {
				Version = version,
				ProjectFileName = project?.FileName.ToString() ?? "",
				TargetFramework = ProjectTargetFrameworkService.GetActiveTargetFramework(project) ?? "",
				ApplicationDefaultFont = (project as MSBuildBasedProject)?.GetEvaluatedProperty("ApplicationDefaultFont") ?? "",
				ProjectAssemblyPath = GetManagedAssemblyPath(project),
				PrimaryFileName = PrimaryFileName,
				DesignerFileName = DesignerCodeFile?.FileName.ToString() ?? "",
				Language = PrimaryFileName.ToString().EndsWith(".vb", StringComparison.OrdinalIgnoreCase) ? "VisualBasic" : "CSharp"
			};
			// Copy-local references are already built metadata. Passing them to the child lets it
			// resolve a custom Control/Component selected in the toolbox without loading project
			// assemblies in the IDE or synchronously invoking MSBuild reference resolution.
			var outputDirectory = Path.GetDirectoryName(snapshot.ProjectAssemblyPath);
			if (!string.IsNullOrEmpty(outputDirectory) && Directory.Exists(outputDirectory))
				snapshot.ReferencedAssemblyPaths.AddRange(Directory.EnumerateFiles(outputDirectory, "*.dll")
					.Where(path => !string.Equals(path, snapshot.ProjectAssemblyPath, StringComparison.OrdinalIgnoreCase)));
			// Third-party items chosen from the custom catalogue are still only paths here. Their
			// metadata was inspected in the workbench, but their code and dependencies load solely
			// into the disposable child along with the normal copy-local project references.
			snapshot.ToolboxAssemblyPaths.AddRange(CustomToolboxCatalog.ReferencedAssemblyPaths());
			// A project reference that was added since the last build, such as by a control from the Toolbox.
			snapshot.ToolboxAssemblyPaths.AddRange(FormsToolboxScopes.FilesToCome(project, snapshot.ReferencedAssemblyPaths.Append(snapshot.ProjectAssemblyPath)));
			foreach (var source in SourceFiles) {
				snapshot.Files.Add(new DesignerSourceFileSnapshot {
					FileName = hostFiles.Give(source.Key, source.Key.FileName.ToString()),
					Kind = source.Key == DesignerCodeFile ? "Designer" : "Source",
					Text = source.Value.Text
				});
			}
			foreach (var resource in ResourcesForHost()) {
				var bytes = ReadResourceBytes(resource);
				snapshot.Files.Add(new DesignerSourceFileSnapshot {
						FileName = hostFiles.Give(resource, resource.FileName.ToString()), Kind = "Resource",
						Base64 = Convert.ToBase64String(bytes)
					});
			}
			AddProjectResourceValues(snapshot, project);
			// A new event handler names its types as the file can: with implicit usings, or the imports of a Visual Basic project, without a namespace.
			if (project is MSBuildBasedProject evaluated)
				snapshot.GlobalUsingNamespaces.AddRange(evaluated.GetEvaluatedProjectItems()
					.Where(item => item.ItemType == (snapshot.Language == "VisualBasic" ? "Import" : "Using") && !String.IsNullOrWhiteSpace(item.EvaluatedInclude)
						&& String.IsNullOrWhiteSpace(item.GetMetadata("Alias")) && !String.Equals(item.GetMetadata("Static"), "true", StringComparison.OrdinalIgnoreCase))
					.Select(item => item.EvaluatedInclude.Trim()).Distinct(StringComparer.Ordinal));
			return snapshot;
		}

		/// <summary>OutputAssemblyFullPath can point at the apphost (an extensionless executable
		/// on Unix, or a ".exe" native shim on Windows) instead of the managed assembly; the
		/// out-of-process host needs the managed ".dll", so prefer the sibling when it exists.</summary>
		static string GetManagedAssemblyPath(IProject project)
		{
			var path = project?.OutputAssemblyFullPath.ToString() ?? "";
			if (String.IsNullOrEmpty(path) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				return path;
			var dll = System.IO.Path.ChangeExtension(path, ".dll");
			return System.IO.File.Exists(dll) ? dll : path;
		}

		void UnloadRemoteDesigner()
		{
			if (remoteControl != null) {
				remoteControl = null;
				base.UserContent = null;
			}
			OutputChannel.WriteResource("WinForms", "Output.WinForms.HostDisposed", "Design host disposed");
			remoteClient?.Dispose();
			remoteClient = null;
			StartNewRemoteOperations();
			inFlightDocuments = null;
			pendingCustomToolboxRefresh = false;
		}

		/// <summary>What the design host wrote to its error stream, for the tests.</summary>
		internal string ChildLog => remoteClient?.ChildLog;

		void RemoteHostExited(object sender, EventArgs e)
		{
			var log = remoteClient?.ChildLog;
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (disposing || remoteControl == null) return;
				remoteControl.ShowDisconnected("The WinForms designer process exited unexpectedly."
					+ (String.IsNullOrWhiteSpace(log) ? "" : Environment.NewLine + Environment.NewLine + log.Trim()));
				propertyContainer.Clear();
			});
		}

		void RemoteHostRecovered(object sender, DesignerSessionState state)
		{
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (disposing || !ReferenceEquals(sender, remoteClient) || remoteControl == null) return;
				if (!state.Accepted) {
					remoteControl.ShowDisconnected("The WinForms designer could not restore the document: " + state.Error);
					return;
				}
				remoteControl.Show(state);
				UpdateOutline(state);
				OutputChannel.WriteResource("WinForms", "Output.WinForms.HostRecovered", "Design host recovered for {0}", PrimaryFile.FileName);
			});
		}

		void RemoteRestartRequested(object sender, EventArgs e)
		{
			var previousControl = remoteControl;
			try {
				LoadRemoteDesigner();
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				if (remoteControl == null && previousControl != null) {
					remoteControl = previousControl;
					base.UserContent = previousControl;
				}
				remoteControl?.ShowDisconnected("The WinForms designer could not restart: " + exception.Message);
			}
		}

		/// <summary>A double click or Enter in the Toolbox, which all documents share. The source beside the design may be the active half.</summary>
		void ToolboxItemInvoked(object sender, SharedToolboxItem item)
		{
			if (!IsInActiveWindow || remoteControl is not { IsVisible: true } || item.Payload is not System.Drawing.Design.ToolboxItem tool) return;
			SharedToolbox.Instance.ResetSelection();
			remoteControl.AddItem(tool);
		}

		void RemoteToolboxDrop(object sender, RemoteToolboxDropEventArgs e)
		{
			ReportRemoteErrors(DropToolboxItemAsync(e));
		}

		async System.Threading.Tasks.Task DropToolboxItemAsync(RemoteToolboxDropEventArgs e)
		{
			if (RemoteDesignerState?.Components.Any(component => String.IsNullOrEmpty(component.Parent)) != true)
				return;
			string name = null;
			await ExecuteRemoteEditAsync(async () => {
				await AddMissingReferenceAsync(e.ControlType);
				// The name is chosen when the edit's turn comes: the one before it may have added a component.
				var state = RemoteDesignerState;
				var root = state.Components.First(component => String.IsNullOrEmpty(component.Parent));
				name = NextRemoteComponentName(e.ControlType);
				return await remoteClient.AddElementAsync(remoteDocumentVersion, String.IsNullOrEmpty(e.ParentName) ? root.Name : e.ParentName,
					new DesignerToolboxItemInfo { TypeName = e.ControlType }, name, e.X, e.Y,
					// What the user has drawn stays where it is.
					new DesignerDropTarget { ConstrainToContainer = e.Size == null, Size = e.Size }, System.Threading.CancellationToken.None);
			});
			SelectRemoteComponents(name);
		}

		void RemoteBoundsChanged(object sender, RemoteBoundsChangedEventArgs e)
			=> ReportRemoteErrors(SetRemoteBoundsAsync(e.ComponentName, e.X, e.Y, e.Width, e.Height));

		void RemoteDeleteRequested(object sender, RemoteComponentEventArgs e)
		{
			try {
				Delete();
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		void RemoteDefaultEventRequested(object sender, RemoteComponentEventArgs e)
		{
			ReportRemoteErrors(ActivateDefaultEventAsync(e.ComponentName));
		}

		async System.Threading.Tasks.Task ActivateDefaultEventAsync(string componentName)
		{
			DesignerSessionState answer = null;
			DesignerSessionState activated;
			try {
				activated = await ExecuteRemoteEditAsync(async () => answer = await remoteClient.ActivateDefaultEventAsync(remoteDocumentVersion, componentName,
					System.Threading.CancellationToken.None));
			} catch (FormsDesignerLoadException) when (answer?.Accepted == false) {
				// A double click on an ImageList: nothing to do, and no error.
				statusNote.Show(answer.Error);
				return;
			}
			var handler = activated.Components.FirstOrDefault(item => item.Name == componentName)?.Events
				.FirstOrDefault(item => !String.IsNullOrEmpty(item.Handler) && (activated.ActivatedEvent == null || item.Name == activated.ActivatedEvent))?.Handler;
			if (!String.IsNullOrEmpty(handler))
				JumpToHandler(handler);
		}

		/// <summary>Smart-tag chevron clicked: fetch the component's DesignerActionList items
		/// AND its designer verbs (both read-only fetches - not an edit, so neither goes through
		/// <see cref="ExecuteRemoteEditAsync"/>) and show them together in a small popup anchored on the
		/// chevron glyph. Verbs (e.g. TabControlDesigner's "Add Tab"/"Remove Tab") are real VS's
		/// right-click context-menu items, not smart-tag content - this client has no separate
		/// right-click menu of its own, so they are folded into the same popup rather than building
		/// a whole second UI surface for a single component type.</summary>
		async void RemoteSmartTagRequested(object sender, RemoteSmartTagRequestedEventArgs e)
		{
			try {
				var actions = await remoteClient.ListSmartTagActionsAsync(remoteDocumentVersion, e.ComponentName,
					System.Threading.CancellationToken.None);
				var verbs = await remoteClient.ListVerbsAsync(remoteDocumentVersion, e.ComponentName,
					System.Threading.CancellationToken.None);
				if (sender is System.Windows.UIElement { IsVisible: false }) return; // closed meanwhile
				if (IsTableLayoutPanel(remoteControl?.State?.Components, e.ComponentName)) {
					ShowSmartTagPopup(e, actions.Accepted ? actions.Items.Where(item => item.Kind == "Property").ToList() : [], [], TableLayoutTaskEntries(e.ComponentName));
					return;
				}
				var properties = remoteControl?.State?.Components?.FirstOrDefault(item => item.Name == e.ComponentName)?.Properties;
				actions.Items.RemoveAll(item => item.Kind == "Editor" && SmartTagText.EditorOf(properties?.FirstOrDefault(property => property.Name == item.MemberName)) == "");
				var visibleVerbs = verbs.Accepted ? SmartTagText.WithoutTasks(verbs.Items.Where(item => item.Visible), actions) : new List<DesignerVerbInfo>();
				if ((!actions.Accepted || actions.Items.Count == 0) && visibleVerbs.Count == 0)
					return;
				ShowSmartTagPopup(e, actions.Accepted ? actions.Items : new List<DesignerSmartTagActionInfo>(), visibleVerbs);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>The one smart-tag/toolstrip-insert popup currently open, if any. A
		/// <c>Popup</c> with <c>StaysOpen=false</c> only auto-closes on a click OUTSIDE its own
		/// bounds; leaving a previous instance open (each call here used to create a brand new
		/// local <c>Popup</c> and never track or close the last one) left an invisible input-
		/// capturing surface behind that ate the next click anywhere else in the IDE - including
		/// the Outline pad - which read as "only the first/root item still responds". Explicitly
		/// closing the previous popup before opening a new one, and clearing this field when a
		/// popup closes itself, keeps at most one ever open.</summary>
		System.Windows.Controls.Primitives.Popup activeDesignerPopup;
		readonly List<(string TypeName, System.Windows.Controls.Button Button)> activeInsertionButtons = new();

		/// <summary>Read-only geometry of the real WPF item-type popup. This is intentionally
		/// exposed for integration tests so they can click its actual button rather than bypassing
		/// the UI through <see cref="AddRemoteToolStripItem"/>.</summary>
		internal object ItemInsertionPopupStatus {
			get {
				if (activeDesignerPopup?.IsOpen != true || activeInsertionButtons.Count == 0)
					return new { open = false, items = Array.Empty<object>() };
				return new {
					open = true,
					items = activeInsertionButtons.Where(item => item.Button.IsVisible).Select(item => {
						var origin = item.Button.PointToScreen(new System.Windows.Point(0, 0));
						var end = item.Button.PointToScreen(new System.Windows.Point(item.Button.ActualWidth, item.Button.ActualHeight));
						return new { typeName = item.TypeName, x = origin.X, y = origin.Y, width = end.X - origin.X, height = end.Y - origin.Y };
					}).ToArray()
				};
			}
		}

		void CloseActiveDesignerPopup()
		{
			if (activeDesignerPopup != null) {
				activeDesignerPopup.IsOpen = false;
				activeDesignerPopup = null;
			}
			activeInsertionButtons.Clear();
		}

		void ShowSmartTagPopup(RemoteSmartTagRequestedEventArgs request, IReadOnlyList<DesignerSmartTagActionInfo> items, IReadOnlyList<DesignerVerbInfo> verbs, IEnumerable<VerbMenuEntry> tasks = null)
		{
			CloseActiveDesignerPopup();
			var componentName = request.ComponentName;
			var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(6) };
			System.Windows.Controls.Grid.SetIsSharedSizeScope(panel, true); // the labels have one width
			var popup = new System.Windows.Controls.Primitives.Popup {
				PlacementTarget = request.Anchor,
				PlacementRectangle = request.Place,
				Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
				StaysOpen = false,
				AllowsTransparency = true,
				Child = new System.Windows.Controls.Border {
					Background = ThemeBrush.Get(System.Windows.SystemColors.WindowBrushKey),
					BorderBrush = ThemeBrush.Get(System.Windows.SystemColors.ActiveBorderBrushKey),
					BorderThickness = new Thickness(1),
					Child = panel
				}
			};
			// Escape, where the keyboard went into the box. A list that is open takes it for itself.
			var isGivenUp = false;
			popup.Child.KeyDown += (_, args) => {
				if (args.Key != System.Windows.Input.Key.Escape) return;
				args.Handled = isGivenUp = true;
				popup.IsOpen = false;
				remoteControl?.Focus();
			};
			foreach (var item in items) {
				switch (item.Kind) {
				case "Header":
					panel.Children.Add(new System.Windows.Controls.TextBlock {
						Text = SmartTagText.Shown(item.DisplayName), FontWeight = System.Windows.FontWeights.Bold, Margin = new Thickness(2, 4, 2, 2) });
					break;
				case "Text":
					panel.Children.Add(new System.Windows.Controls.TextBlock { Text = SmartTagText.Shown(item.DisplayName), Margin = new Thickness(2) });
					break;
				case "Method": {
					var button = new System.Windows.Controls.Button { Content = new System.Windows.Controls.TextBlock { Text = SmartTagText.Shown(item.DisplayName) }, Margin = new Thickness(2), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left };
					var captured = item;
					button.Click += async (buttonSender, buttonArgs) => {
						popup.IsOpen = false;
						await InvokeSmartTagMethodAsync(componentName, captured);
					};
					panel.Children.Add(button);
					break;
				}
				case "Editor": {
					var button = new System.Windows.Controls.Button { Content = new System.Windows.Controls.TextBlock { Text = SmartTagText.Shown(item.DisplayName) }, Margin = new Thickness(2), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left };
					button.Click += (_, _) => {
						popup.IsOpen = false;
						OpenTaskEditor(request, item.MemberName);
					};
					panel.Children.Add(button);
					break;
				}
				case "Property": {
					var row = new System.Windows.Controls.Grid { Margin = new Thickness(2) };
					row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto, MinWidth = 90, SharedSizeGroup = "Label" });
					row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
					row.Children.Add(new System.Windows.Controls.TextBlock {
						Text = SmartTagText.Shown(item.DisplayName), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = System.Windows.VerticalAlignment.Center });
					var owner = String.IsNullOrEmpty(item.PropertyOwnerElementId) ? componentName : item.PropertyOwnerElementId;
					System.Windows.FrameworkElement editor;
					if (item.TypeName == "System.Boolean") {
						var check = new System.Windows.Controls.CheckBox { IsChecked = String.Equals(item.Value, "True", StringComparison.OrdinalIgnoreCase) };
						check.Click += async (checkSender, checkArgs) =>
							await CommitSmartTagPropertyAsync(owner, item, check.IsChecked == true ? "True" : "False");
						editor = check;
					} else if (item.IsEnum && item.AllowedValues.Count > 0) {
						var combo = new System.Windows.Controls.ComboBox { Width = 120 };
						foreach (var allowed in item.AllowedValues) combo.Items.Add(allowed);
						combo.SelectedItem = item.Value;
						combo.SelectionChanged += async (comboSender, comboArgs) => {
							if (combo.SelectedItem is string selected)
								await CommitSmartTagPropertyAsync(owner, item, selected);
						};
						editor = combo;
					} else {
						var text = new System.Windows.Controls.TextBox { Text = item.Value, Width = 120 };
						text.LostFocus += async (textSender, textArgs) => {
							if (!isGivenUp) await CommitSmartTagPropertyAsync(owner, item, text.Text);
						};
						text.KeyDown += async (textSender, keyArgs) => {
							if (keyArgs.Key == System.Windows.Input.Key.Enter)
								await CommitSmartTagPropertyAsync(owner, item, text.Text);
						};
						editor = text;
					}
					System.Windows.Controls.Grid.SetColumn(editor, 1);
					row.Children.Add(editor);
					panel.Children.Add(row);
					break;
				}
				}
			}
			if (items.Count > 0 && verbs.Count > 0)
				panel.Children.Add(new System.Windows.Controls.Separator { Margin = new Thickness(0, 4, 0, 4) });
			foreach (var verb in verbs) {
				var button = new System.Windows.Controls.Button {
					Content = new System.Windows.Controls.TextBlock { Text = SmartTagText.Shown(verb.Text) }, Margin = new Thickness(2), IsEnabled = verb.Enabled,
					HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
					ToolTip = String.IsNullOrEmpty(verb.Description) ? null : verb.Description
				};
				var captured = verb;
				button.Click += async (buttonSender, buttonArgs) => {
					popup.IsOpen = false;
					await InvokeVerbAsync(componentName, captured);
				};
				panel.Children.Add(button);
			}
			foreach (var task in tasks ?? []) {
				var button = new System.Windows.Controls.Button {
					Content = new System.Windows.Controls.TextBlock { Text = task.Header }, Margin = new Thickness(2), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left
				};
				button.Click += (_, _) => {
					popup.IsOpen = false;
					task.Invoke();
				};
				panel.Children.Add(button);
			}
			var designer = remoteControl;
			popup.Closed += (popupSender, popupArgs) => {
				if (activeDesignerPopup == popup) activeDesignerPopup = null;
				if (activeDesignerPopup == null && designer != null) designer.IsTaskBoxOpen = false; // not when the next box is open already
			};
			activeDesignerPopup = popup;
			popup.IsOpen = true;
			if (designer != null) designer.IsTaskBoxOpen = popup.IsOpen;
		}

		/// <summary>Opens the editor that the Properties pad has for the property.</summary>
		void OpenTaskEditor(RemoteSmartTagRequestedEventArgs request, string propertyName)
		{
			var component = RemoteDesignerState?.Components?.FirstOrDefault(item => item.Name == request.ComponentName);
			if (component == null) return;
			var instance = new RemoteComponentPropertyProxy(this, component);
			var property = TypeDescriptor.GetProperties(instance)[propertyName];
			var owner = System.Windows.Window.GetWindow(request.Anchor);
			switch (SmartTagText.EditorOf(component.Properties?.FirstOrDefault(item => item.Name == propertyName))) {
				case "Items": _ = CollectionItemsEditing.Edit(instance, property, owner, Report); break;
				case "Images": _ = ImageListEditing.EditAsync(instance, property, owner, Report); break;
				case "Image": ResourceImagePropertyEditor.Choose(request.Anchor, instance, property, request.Place); break;
				case "Mask": FormsRowEditor.Run(window => MaskEditor.EditAsync(instance, property.GetValue(instance) as string ?? "", window), owner); break;
			}

			static void Report(Exception exception)
			{
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		async System.Threading.Tasks.Task InvokeSmartTagMethodAsync(string componentName, DesignerSmartTagActionInfo item)
		{
			try {
				await ExecuteRemoteEditAsync(() => remoteClient.InvokeSmartTagMethodAsync(remoteDocumentVersion, componentName,
					item.ListIndex, item.ItemIndex, System.Threading.CancellationToken.None));
			} catch (OperationCanceledException exception) {
				AddInLog.Log.Debug("Forms designer: " + exception.Message);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>One designer verb as the context menu renders it, prepared here so
		/// DesignerVerbsAnchor - which the AddIn tree calls synchronously - never has to make
		/// the RPC itself.</summary>
		internal sealed class VerbMenuEntry
		{
			/// <summary>The name in code; that of our own entries is English.</summary>
			public string Text { get; set; }
			/// <summary>What the user reads.</summary>
			public string Header { get => field ?? Text; set; }
			public string Description { get; set; }
			public bool Enabled { get; set; }
			public Action Invoke { get; set; }
		}

		/// <summary>Verbs for the component that was last right-clicked, read by
		/// DesignerVerbsAnchor while the menu is being built.</summary>
		internal IReadOnlyList<VerbMenuEntry> PendingVerbMenuEntries { get; private set; }

		/// <summary>Right-click on the design surface: show the designer context menu the AddIn tree
		/// declares, with the clicked component's designer verbs (TabControlDesigner's Add
		/// Tab/Remove Tab, and whatever any other component's designer exposes) spliced in where
		/// DesignerVerbsAnchor sits.
		///
		/// The menus (FormsDesignerExtension's context menus) were declared for the old
		/// in-process designer and then orphaned by the move out of process - nothing built them any
		/// more. Building them here rather than assembling a menu by hand is what brings back View
		/// Code, Bring to Front/Send to Back, Align to Grid, Show Tab Order, Lock Controls,
		/// Cut/Copy/Paste/Delete and Properties, all of which already have working commands, AND
		/// keeps their content declared in one place, FormsDesignerExtension.
		///
		/// Verbs are a Microsoft-backend feature (design/list-verbs answers Accepted=false on the
		/// portable fork), so on Libre the verb group is simply absent rather than an error.</summary>
		async void RemoteContextMenuRequested(object sender, RemoteComponentEventArgs e)
		{
			await ShowDesignerContextMenuAsync(e.ComponentName,
				(name, components) => MenuPathFor(name, components, tray: false));
		}

		/// <summary>Right-click on the COMPONENT TRAY, which the AddIn tree gives its own two menus:
		/// one for an entry, one for the tray's own background.</summary>
		/// <remarks>
		/// Tray components (Timers, BindingSources, ImageLists - anything with no on-form
		/// representation) are only reachable here, so without this they had no context menu at all
		/// while every control on the surface had one.
		/// </remarks>
		async void RemoteTrayContextMenuRequested(object sender, RemoteComponentEventArgs e)
		{
			await ShowDesignerContextMenuAsync(e.ComponentName,
				(name, components) => MenuPathFor(name, components, tray: true));
		}

		async System.Threading.Tasks.Task ShowDesignerContextMenuAsync(
			string componentName, Func<string, List<DesignerComponentInfo>, string> pathFor)
		{
			try {
				CloseActiveDesignerPopup();
				var path = await PrepareContextMenuAsync(componentName, pathFor);
				// ShowContextMenu both builds and opens, and expands menu builders synchronously as
				// it goes - which is why PrepareContextMenuAsync had to await the verbs first.
				// Fully qualified: ICSharpCode.Core.WinForms has a MenuService of its own, and this
				// file sees both.
				ICSharpCode.Core.Presentation.MenuService.ShowContextMenu(remoteControl, this, path);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>Routes the WPF application commands on the design surface to this view content's
		/// own handler implementations.</summary>
		/// <remarks>
		/// Without this the designer's Cut/Copy/Paste/Delete, Undo/Redo and F1 help are all dead.
		/// Menu items declared in the AddIn tree with `command="Cut"` resolve to
		/// `ApplicationCommands.Cut` - a WPF RoutedUICommand, inert without a CommandBinding up the
		/// tree - and Ctrl+Z/Ctrl+C reach the same commands through WPF's own input bindings. The
		/// **only** place in the app that binds these is `SDWindowsFormsHost`, which bridges ten of
		/// them to `IClipboardHandler` / `IUndoHandler` / `IContextHelpProvider` / `IPrintable`. The
		/// old in-process designer was a WinForms control hosted inside that, so it was covered for
		/// free; this surface is plain WPF and routes straight past it, finds no binding, and
		/// reports CanExecute=false. Every handler was already implemented on this class - the
		/// clipboard one down to `ComponentClipboard`, undo down to its own
		/// document-snapshot stacks - and nothing was calling any of them.
		///
		/// **Any WinForms-era plumbing attached to `SDWindowsFormsHost` is a candidate for the same
		/// bug**: a WPF replacement view silently inherits none of it.
		///
		/// `IPrintable` is deliberately absent: this class does not implement it, so binding Print
		/// would produce a live-looking menu item that cannot work.
		///
		/// Verified with od.forms-designer.describe-context-menu, which reports each item's real
		/// enabled state: the clipboard items came back "(disabled)" while every other item in the
		/// same menu was live. Any list of menu labels alone would have looked perfectly healthy.
		/// </remarks>
		void BindHostedViewCommands(System.Windows.UIElement surface)
		{
			void Bind(System.Windows.Input.RoutedUICommand command, Action execute, Func<bool> canExecute)
			{
				surface.CommandBindings.Add(new System.Windows.Input.CommandBinding(command,
					(_, args) => { execute(); args.Handled = true; },
					(_, args) => { args.CanExecute = canExecute(); args.Handled = true; }));
			}
			Bind(System.Windows.Input.ApplicationCommands.Cut, Cut, () => EnableCut);
			Bind(System.Windows.Input.ApplicationCommands.Copy, Copy, () => EnableCopy);
			Bind(System.Windows.Input.ApplicationCommands.Paste, Paste, () => EnablePaste);
			Bind(System.Windows.Input.ApplicationCommands.Delete, Delete, () => EnableDelete);
			Bind(System.Windows.Input.ApplicationCommands.SelectAll, SelectAll, () => EnableSelectAll);
			Bind(System.Windows.Input.ApplicationCommands.Undo, Undo, () => EnableUndo);
			Bind(System.Windows.Input.ApplicationCommands.Redo, Redo, () => EnableRedo);
			Bind(System.Windows.Input.ApplicationCommands.Help, ShowHelp, () => true);
		}

		/// <summary>Whether a built menu item would actually be clickable.</summary>
		/// <remarks>
		/// `IsEnabled` alone is not the answer for a command-bound item: WPF leaves it true until
		/// the command reports otherwise, and a RoutedCommand only reports once it has been asked.
		/// So the command is queried directly, with the design surface as the target - the same
		/// element the opened menu would route through.
		/// </remarks>
		bool IsMenuItemEnabled(System.Windows.Controls.MenuItem item)
		{
			if (item.Command is System.Windows.Input.RoutedCommand routed)
				return routed.CanExecute(item.CommandParameter, remoteControl);
			if (item.Command != null)
				return item.Command.CanExecute(item.CommandParameter);
			return item.IsEnabled;
		}

		/// <summary>Prepares the verb entries for <paramref name="componentName"/> and returns which
		/// declared menu applies to it.</summary>
		/// <remarks>
		/// Shared by the right-click handler and DescribeContextMenuAsync so the described menu is
		/// the same menu that opens, not a reimplementation that could drift from it.
		/// </remarks>
		async System.Threading.Tasks.Task<string> PrepareContextMenuAsync(
			string componentName, Func<string, List<DesignerComponentInfo>, string> pathFor)
		{
			var components = RemoteDesignerState?.Components?.ToList();
			PendingVerbMenuEntries = String.IsNullOrEmpty(componentName)
				? null
				: await GatherVerbMenuEntriesAsync(componentName, components);
			return pathFor(componentName, components);
		}

		/// <summary>Maps the decision made by <see cref="DesignerContextMenuPolicy"/> onto the four
		/// menus this AddIn declares - the single place those path names appear.</summary>
		static string MenuPathFor(string componentName, List<DesignerComponentInfo> components, bool tray = false)
		{
			var clicked = String.IsNullOrEmpty(componentName) ? null
				: components?.FirstOrDefault(item => item.Name == componentName);
			// A name that resolves to nothing is treated as background: the component tree comes
			// from a snapshot while the name comes from a live hit-test, so they can disagree.
			var target = DesignerContextMenuPolicy.TargetFor(tray,
				clicked == null ? null : componentName, clicked?.Parent);
			return target switch {
				DesignerContextMenuTarget.SurfaceComponent => FormsDesignerExtension.SelectionMenu.AddInTreePath,
				DesignerContextMenuTarget.SurfaceRoot => FormsDesignerExtension.ContainerMenu.AddInTreePath,
				DesignerContextMenuTarget.TrayComponent => FormsDesignerExtension.TraySelectionMenu.AddInTreePath,
				_ => FormsDesignerExtension.ComponentTrayMenu.AddInTreePath
			};
		}

		/// <summary>Builds the context menu for a component WITHOUT opening it and reports the item
		/// labels, so the menu's content can actually be asserted.</summary>
		/// <remarks>
		/// This exists because a WPF ContextMenu is its own top-level window and is therefore
		/// invisible to both of DevFlow's observation channels - it appears in no screenshot and in
		/// no ui/tree. Verifying it by opening it is impossible; only a human can see it. So the
		/// feature is split at the popup boundary: this builds the menu through exactly the same
		/// path the right-click uses, minus the opening, and returns what a viewer would read.
		/// </remarks>
		internal async System.Threading.Tasks.Task<IReadOnlyList<string>> DescribeContextMenuAsync(string componentName, bool tray = false)
		{
			var components = RemoteDesignerState?.Components?.ToList();
			var entries = String.IsNullOrEmpty(componentName)
				? null
				: await GatherVerbMenuEntriesAsync(componentName, components);
			PendingVerbMenuEntries = entries;
			var path = MenuPathFor(componentName, components, tray);
			var labels = new List<string>();
			foreach (var item in ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(remoteControl, this, path, "ContextMenu")) {
				switch (item) {
					case System.Windows.Controls.Separator:
						labels.Add("---");
						break;
					case System.Windows.Controls.MenuItem menuItem:
						// The enabled state matters as much as the label: an item declared with
						// command="Cut" resolves to a WPF RoutedUICommand, which is dead unless
						// something in the tree owns a CommandBinding for it. A greyed-out item
						// looks identical to a working one in any list of labels.
						var label = StringParser.Parse(menuItem.Header?.ToString() ?? "?");
						labels.Add(IsMenuItemEnabled(menuItem) ? label : label + " (disabled)");
						break;
					default:
						// Menu items the AddIn tree produced that are neither - recorded by type so a
						// regression shows up as an unexpected entry rather than a silent gap.
						labels.Add("<" + item?.GetType().Name + ">");
						break;
				}
			}
			return labels;
		}

		/// <summary>Lists the clicked component's verbs and those of its containers, collapsed by
		/// DesignerVerbMenuPlanner.</summary>
		/// <remarks>
		/// The container walk is the reason Add Tab is reachable at all: those verbs belong to the
		/// TabControl's designer, but a TabControl's surface is almost entirely covered by its pages,
		/// so right-clicking the page area - the obvious gesture for "add another tab" - resolves to
		/// a TabPage, whose own designer publishes no verbs. Confirmed against the live designer:
		/// list-verbs returns Add Tab/Remove Tab for tabControl1 and an empty list for tabPage1.
		/// </remarks>
		async System.Threading.Tasks.Task<IReadOnlyList<VerbMenuEntry>> GatherVerbMenuEntriesAsync(
			string componentName, List<DesignerComponentInfo> components)
		{
			// Innermost-first, which is the order Plan needs to let the nearest owner win a
			// duplicate verb name.
			var gathered = new List<(string Owner, DesignerVerbInfo Verb)>();
			var chain = DesignerVerbMenuPlanner.ComponentAndItsContainers(componentName,
				name => components?.FirstOrDefault(item => item.Name == name)?.Parent);
			foreach (var owner in chain) {
				DesignerVerbs verbs = null;
				try {
					verbs = await remoteClient.ListVerbsAsync(remoteDocumentVersion, owner,
						System.Threading.CancellationToken.None);
				} catch (Exception exception) {
					// A component whose designer refuses to enumerate verbs must still get a menu -
					// everything else the .addin declares is still meaningful.
					AddInLog.Log.Warn("Forms designer: list-verbs failed for " + owner + ": " + exception.Message);
				}
				// All verbs of TableLayoutPanelDesigner are for rows and columns, and they change only the live table: verb sync never writes the
				// style list. TableLayoutTrackMenuEntries has the same for the source. Their texts are in the language of Windows.
				if (verbs?.Accepted != true || IsTableLayoutPanel(components, owner))
					continue;
				foreach (var verb in verbs.Items.Where(item => item.Visible))
					gathered.Add((owner, verb));
			}
			var entries = new List<VerbMenuEntry>();
			if (IsTableLayoutPanel(components, componentName))
				entries.AddRange(TableLayoutTrackMenuEntries(componentName));
			foreach (var planned in DesignerVerbMenuPlanner.Plan(gathered
				.Select(entry => new DesignerVerbCandidate(entry.Owner, entry.Verb.Text, entry.Verb.Index)))) {
				var source = gathered.First(entry => entry.Owner == planned.OwnerName && entry.Verb.Text == planned.Text);
				var capturedVerb = source.Verb;
				var capturedOwner = planned.OwnerName;
				entries.Add(new VerbMenuEntry {
					Text = planned.Text,
					Description = source.Verb.Description,
					Enabled = source.Verb.Enabled,
					// Invoking targets the OWNER, not what was right-clicked - the whole point of
					// the container walk is that those differ.
					Invoke = async () => await InvokeVerbAsync(capturedOwner, capturedVerb)
				});
			}
			return entries;
		}

		static bool IsTableLayoutPanel(List<DesignerComponentInfo> components, string name)
			=> components?.FirstOrDefault(item => item.Name == name)?.Type == "System.Windows.Forms.TableLayoutPanel";

		/// <summary>Row/column commands for a selected TableLayoutPanel that edit the designer source
		/// through the host; the host refuses an unprovable track list or an occupied last track.</summary>
		IEnumerable<VerbMenuEntry> TableLayoutTrackMenuEntries(string componentName)
		{
			foreach (var task in TableLayoutTaskEntries(componentName)) yield return task;
			VerbMenuEntry Entry(string text, Func<System.Threading.Tasks.Task<DesignerSessionState>> edit) => new() {
				Text = text, Header = DesignerText.TableCommand(text), Enabled = true,
				Invoke = () => ReportRemoteErrors(ExecuteRemoteEditAsync(edit))
			};
			var none = System.Threading.CancellationToken.None;
			// The row/column under the right-click point; the host moves the children or refuses.
			if (remoteControl?.TableLayoutTrackAtContextPoint(componentName, false) is { } column) {
				yield return Entry("Insert Column Before", () => remoteClient.InsertTableLayoutTrackAsync(remoteDocumentVersion, componentName, false, column, none));
				yield return Entry("Remove This Column", () => remoteClient.RemoveTableLayoutTrackAtAsync(remoteDocumentVersion, componentName, false, column, none));
			}
			if (remoteControl?.TableLayoutTrackAtContextPoint(componentName, true) is { } row) {
				yield return Entry("Insert Row Before", () => remoteClient.InsertTableLayoutTrackAsync(remoteDocumentVersion, componentName, true, row, none));
				yield return Entry("Remove This Row", () => remoteClient.RemoveTableLayoutTrackAtAsync(remoteDocumentVersion, componentName, true, row, none));
			}
			// The "Edit Rows and Columns" dialog's Size Type, for the track under the pointer.
			foreach (var sizeType in new[] { "Absolute", "Percent", "AutoSize" }) {
				var captured = sizeType;
				if (remoteControl?.TableLayoutTrackAtContextPoint(componentName, false) is { } sizedColumn)
					yield return Entry("Column Size: " + captured, () => remoteClient.SetTableLayoutTrackUnitAsync(remoteDocumentVersion, componentName, false, sizedColumn, captured, none));
			}
			foreach (var sizeType in new[] { "Absolute", "Percent", "AutoSize" }) {
				var captured = sizeType;
				if (remoteControl?.TableLayoutTrackAtContextPoint(componentName, true) is { } sizedRow)
					yield return Entry("Row Size: " + captured, () => remoteClient.SetTableLayoutTrackUnitAsync(remoteDocumentVersion, componentName, true, sizedRow, captured, none));
			}
		}

		/// <summary>Those that need no place: they are in the tag of the table, too.</summary>
		IEnumerable<VerbMenuEntry> TableLayoutTaskEntries(string componentName)
		{
			VerbMenuEntry Entry(string text, Func<System.Threading.Tasks.Task> edit) => new() { Text = text, Header = DesignerText.TableCommand(text), Enabled = true, Invoke = () => ReportRemoteErrors(edit()) };
			var none = System.Threading.CancellationToken.None;
			yield return Entry("Edit Rows and Columns...", () => EditTableLayoutTracksAsync(componentName));
			yield return Entry("Add Column", () => ExecuteRemoteEditAsync(() => remoteClient.AddTableLayoutTrackAsync(remoteDocumentVersion, componentName, false, none)));
			yield return Entry("Add Row", () => ExecuteRemoteEditAsync(() => remoteClient.AddTableLayoutTrackAsync(remoteDocumentVersion, componentName, true, none)));
			yield return Entry("Remove Last Column", () => ExecuteRemoteEditAsync(() => remoteClient.RemoveTableLayoutTrackAsync(remoteDocumentVersion, componentName, false, none)));
			yield return Entry("Remove Last Row", () => ExecuteRemoteEditAsync(() => remoteClient.RemoveTableLayoutTrackAsync(remoteDocumentVersion, componentName, true, none)));
		}

		async System.Threading.Tasks.Task EditTableLayoutTracksAsync(string componentName)
		{
			var none = System.Threading.CancellationToken.None;
			var client = remoteClient;
			var control = remoteControl;
			var source = await remoteOperations.Run(() => client.GetTableLayoutTracksAsync(remoteDocumentVersion, componentName, none));
			EnsureStillShown(client, control);
			if (!source.Accepted)
				throw new FormsDesignerLoadException(source.Error);
			if (TableLayoutTracksDialog.Show(DialogOwner.ActiveOr(Application.Current?.MainWindow), source, out var rows, out var columns))
				await ExecuteRemoteEditAsync(() => remoteClient.ApplyTableLayoutTracksAsync(remoteDocumentVersion, componentName, rows, columns, none));
		}

		/// <summary>Builds the context menu's verb entries for a component and runs the one with the
		/// given label, as clicking it would (automation seam).</summary>
		internal async System.Threading.Tasks.Task<bool> InvokeContextMenuEntryAsync(string componentName, string label)
		{
			await DescribeContextMenuAsync(componentName);
			var entry = PendingVerbMenuEntries?.FirstOrDefault(item => item.Text == label);
			if (entry == null || !entry.Enabled)
				return false;
			entry.Invoke();
			await WhenRemoteIdleAsync();
			return true;
		}

		async System.Threading.Tasks.Task InvokeVerbAsync(string componentName, DesignerVerbInfo verb)
		{
			try {
				await ExecuteRemoteEditAsync(() => remoteClient.InvokeVerbAsync(remoteDocumentVersion, componentName,
					verb.Index, System.Threading.CancellationToken.None));
			} catch (OperationCanceledException exception) {
				AddInLog.Log.Debug("Forms designer: " + exception.Message);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		async System.Threading.Tasks.Task CommitSmartTagPropertyAsync(string ownerElementId, DesignerSmartTagActionInfo item, string value)
		{
			try {
				await ExecuteRemoteEditAsync(() => item.IsSetByList
					? remoteClient.InvokeSmartTagMethodAsync(remoteDocumentVersion, ownerElementId, item.ListIndex, item.ItemIndex, System.Threading.CancellationToken.None, value)
					: remoteClient.SetPropertyAsync(remoteDocumentVersion, ownerElementId, item.MemberName, value, System.Threading.CancellationToken.None));
			} catch (OperationCanceledException exception) {
				AddInLog.Log.Debug("Forms designer: " + exception.Message);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>ToolStrip/StatusStrip/MenuStrip "insert new item" chevron clicked: show a small
		/// dropdown of item type names appropriate to the strip kind.</summary>
		void RemoteToolStripInsertRequested(object sender, RemoteToolStripInsertRequestedEventArgs e)
		{
			try {
				CloseActiveDesignerPopup();
				var itemTypes = e.ComponentType switch {
					// Mirrors LibreWinForms/real WinForms System.Windows.Forms.Design.ToolStripDesignerUtils'
					// s_newItemTypesForXxx lists exactly (order included - "default item is
					// determined by being first in the list").
					"System.Windows.Forms.MenuStrip" => new[] { "ToolStripMenuItem", "ToolStripComboBox", "ToolStripTextBox" },
					"System.Windows.Forms.StatusStrip" => new[] { "ToolStripStatusLabel", "ToolStripProgressBar", "ToolStripDropDownButton", "ToolStripSplitButton" },
					_ => new[] { "ToolStripButton", "ToolStripLabel", "ToolStripSplitButton", "ToolStripDropDownButton", "ToolStripSeparator", "ToolStripComboBox", "ToolStripTextBox", "ToolStripProgressBar" }
				};
				var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(4) };
				var popup = new System.Windows.Controls.Primitives.Popup {
					PlacementTarget = e.Anchor,
					Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
					StaysOpen = false,
					AllowsTransparency = true,
					Child = new System.Windows.Controls.Border {
						Background = ThemeBrush.Get(System.Windows.SystemColors.WindowBrushKey),
						BorderBrush = ThemeBrush.Get(System.Windows.SystemColors.ActiveBorderBrushKey),
						BorderThickness = new Thickness(1),
						Child = panel
					}
				};
				foreach (var itemType in itemTypes) {
					// Icon column + text column, matching the real WinForms designer's
					// NewItemsContextMenuStrip (ToolStripDesignerUtils.GetNewItemDropDown) row
					// shape. The icon is the type's REAL embedded WinForms toolbox icon (VS's own
					// convention, System.Drawing.ToolboxBitmapAttribute.GetImageFromResource via
					// design/get-type-icon) - not a VS chrome icon from the VS2017 Image Library,
					// which has no WinForms-control icons at all.
					var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(2) };
					var iconHost = new System.Windows.Controls.Border {
					Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0),
					Child = new System.Windows.Shapes.Rectangle { Width = 9, Height = 9, Fill = System.Windows.Media.Brushes.SeaGreen }
				};
					row.Children.Add(iconHost);
					_ = LoadTypeIconAsync("System.Windows.Forms." + itemType, iconHost);
					row.Children.Add(new System.Windows.Controls.TextBlock { Text = ToolStripItemDisplayName(itemType), VerticalAlignment = System.Windows.VerticalAlignment.Center });
					var button = new System.Windows.Controls.Button { Content = row, Margin = new Thickness(0), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left, Padding = new Thickness(4, 2, 8, 2) };
					button.Click += (buttonSender, buttonArgs) => {
						popup.IsOpen = false;
						AddRemoteToolStripItem(e.ComponentName, itemType);
					};
					activeInsertionButtons.Add((itemType, button));
					panel.Children.Add(button);
				}
				popup.Closed += (popupSender, popupArgs) => {
					if (activeDesignerPopup == popup) activeDesignerPopup = null;
					activeInsertionButtons.Clear();
					AddInLog.Log.Debug("Item menu of " + e.ComponentName + " closed; left button " + System.Windows.Input.Mouse.LeftButton);
				};
				activeDesignerPopup = popup;
				// This request originates in the mouse-up that ends the click on the bitmap proxy. Open
				// the StaysOpen=false popup after that input route, so it cannot take the same event as
				// a click outside it and close; the next real click selects an item type.
				System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => {
					if (activeDesignerPopup == popup)
						popup.IsOpen = true;
					AddInLog.Log.Debug("Item menu of " + e.ComponentName + (popup.IsOpen ? " opened" : " not opened") + "; left button " + System.Windows.Input.Mouse.LeftButton);
				}), System.Windows.Threading.DispatcherPriority.Background);
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>"ToolStripSplitButton" -&gt; "SplitButton", matching the real designer's
		/// NewItemsContextMenuStrip row text (it labels by the CLR type name minus the
		/// "ToolStrip" prefix - "MenuItem" also comes out this way for ToolStripMenuItem).</summary>
		static string ToolStripItemDisplayName(string itemType) =>
			itemType.StartsWith("ToolStrip", StringComparison.Ordinal) ? itemType["ToolStrip".Length..] : itemType;

		/// <summary>Fetches the real WinForms toolbox icon (design/get-type-icon) for
		/// <paramref name="fullTypeName"/> and shows it inside <paramref name="host"/>. Leaves
		/// the host's existing placeholder-swatch content in place (never clears it first) if the
		/// RPC fails, returns no icon (e.g. unsupported on the Libre backend, or a type with no
		/// embedded resource), or the popup closes before the fetch completes.</summary>
		async System.Threading.Tasks.Task LoadTypeIconAsync(string fullTypeName, System.Windows.Controls.Border host)
		{
			try {
				if (!IsRemoteDesignerLoaded) return;
				var png = await remoteClient.GetTypeIconAsync(fullTypeName, System.Threading.CancellationToken.None);
				if (String.IsNullOrEmpty(png)) return;
				var bytes = Convert.FromBase64String(png);
				var bitmap = new System.Windows.Media.Imaging.BitmapImage();
				using (var stream = new MemoryStream(bytes)) {
					bitmap.BeginInit();
					bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
					bitmap.StreamSource = stream;
					bitmap.EndInit();
				}
				bitmap.Freeze();
				var image = new System.Windows.Controls.Image { Source = bitmap, Width = 16, Height = 16, SnapsToDevicePixels = true };
				System.Windows.Media.RenderOptions.SetBitmapScalingMode(image, System.Windows.Media.BitmapScalingMode.NearestNeighbor);
				host.Child = image;
			} catch {
				// Keep whatever placeholder the caller already put in `host` - a missing icon is
				// cosmetic, never worth surfacing as an error dialog.
			}
		}

		void AddRemoteToolStripItem(string stripName, string itemType)
			=> ReportRemoteErrors(ExecuteRemoteEditAsync(() => {
				var newItemId = NewComponentName.Prefix(itemType, IsVisualBasicForm);
				// In C# the first one has no number.
				if (IsVisualBasicForm || UsedRemoteNames(RemoteDesignerState).Contains(newItemId))
					newItemId = NextRemoteComponentName(itemType);
				return remoteClient.AddToolStripItemAsync(remoteDocumentVersion, stripName, itemType, "", newItemId,
					System.Threading.CancellationToken.None);
			}));

		/// <summary>A name typed into a MenuStrip's "Type Here" cell: create the item and give it
		/// that text. Both RPCs run inside one edit so the pair is a single undo step,
		/// the way committing the real template node is.</summary>
		void RemoteToolStripTypeHereCommitted(object sender, RemoteToolStripTypeHereEventArgs e)
		{
			if (TakesTypedText(sender))
				ReportRemoteErrors(AddTypedToolStripItemAsync(e));
		}

		/// <summary>An editor on the canvas commits when it loses the focus, which it also does when the closed design goes off the screen.</summary>
		bool TakesTypedText(object sender) => !disposing && ReferenceEquals(sender, remoteControl);

		System.Threading.Tasks.Task AddTypedToolStripItemAsync(RemoteToolStripTypeHereEventArgs e)
			=> ExecuteRemoteEditAsync(async () => {
				var client = remoteClient;
				var newItemId = NewComponentName.FromText(e.Text ?? "", e.ItemTypeName, IsVisualBasicForm, UsedRemoteNames(RemoteDesignerState))
					?? NextRemoteComponentName(e.ItemTypeName);
				await client.AddToolStripItemAsync(remoteDocumentVersion, e.ComponentName, e.ItemTypeName, e.ParentItemId,
					newItemId, System.Threading.CancellationToken.None);
				return await client.SetPropertyAsync(remoteDocumentVersion, newItemId, "Text", e.Text,
					System.Threading.CancellationToken.None);
			});

		/// <summary>The names that a new component cannot have: those of the components and of the members in the user's code.</summary>
		HashSet<string> UsedRemoteNames(DesignerSessionState state)
			=> new((state?.Components.Select(component => component.Name) ?? []).Concat(state?.MemberNames ?? []), IsVisualBasicForm ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

		/// <summary>An unused component name derived from the type's short name, matching the
		/// designer's own "button1, button2, ..." convention, or "Button1" in Visual Basic.</summary>
		string NextRemoteComponentName(string itemTypeName)
		{
			var existing = UsedRemoteNames(RemoteDesignerState);
			var baseName = NewComponentName.Prefix(itemTypeName, IsVisualBasicForm);
			var name = baseName + "1";
			for (var index = 2; existing.Contains(name); index++)
				name = baseName + index;
			return name;
		}

		/// <summary>Mirrors the selection into the child's real ISelectionService so the genuine
		/// design-time chrome renders into the next frame (see
		/// DesignerHostService.SetSelection). It waits for the edits before it, but is none itself:
		/// selecting something must not push an undo entry. Only the newest selection is sent, and a
		/// frame that comes while the user drags is shown when the drag has ended.</summary>
		void SyncRemoteSelection(string[] elementIds)
		{
			if (IsRemoteDesignerLoaded)
				_ = SyncRemoteSelectionAsync(elementIds, ++selectionMirror);
		}

		long selectionMirror;

		async System.Threading.Tasks.Task SyncRemoteSelectionAsync(string[] elementIds, long mirror)
		{
			try {
				await remoteOperations.Run(async () => {
					if (mirror != selectionMirror || !IsRemoteDesignerLoaded) return false;
					var client = remoteClient;
					var control = remoteControl;
					var state = await client.SetSelectionAsync(remoteDocumentVersion, elementIds, System.Threading.CancellationToken.None);
					if (state.Accepted && mirror == selectionMirror && IsStillShown(client, control))
						control.ShowSelectionFrame(state);
					return true;
				});
			} catch (Exception exception) {
				// A failed selection mirror must not break selecting things in the IDE.
				AddInLog.Log.Warn("Forms designer: could not mirror selection into the child: " + exception.Message);
			}
		}

		/// <summary>See <see cref="SharpZoom"/>.</summary>
		System.Threading.Tasks.Task<DesignerRenderFrame> RedrawAsync(RemoteFormsDesignerControl control, int scale, int editScale)
			=> remoteOperations.Run(async () => {
				var client = remoteClient;
				if (!IsRemoteDesignerLoaded || !IsStillShown(client, control)) return null;
				var state = await client.RenderAsync(remoteDocumentVersion, scale, editScale, System.Threading.CancellationToken.None);
				if (!state.Accepted || !IsStillShown(client, control)) return null;
				control.ShowRedrawn(state);
				return state.Render ?? new DesignerRenderFrame();
			});

		const int MaximumRealFrameTries = 6;
		int realFrameTries;
		long realFrameRequest;

		/// <summary>The host shows a replacement while the GPU is slow, and cannot say when the real picture is there: asks for
		/// it after 2, 4, 8 ... s, by selecting what is selected. Any other answer shown meanwhile starts the wait again.</summary>
		async void RemoteStateShown(object sender, EventArgs e)
		{
			var control = (RemoteFormsDesignerControl)sender;
			var request = ++realFrameRequest;
			if (!control.ShowsTemporaryFrame) {
				realFrameTries = 0;
				return;
			}
			if (realFrameTries >= MaximumRealFrameTries) return;
			await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2 << realFrameTries));
			if (request != realFrameRequest || disposing || !ReferenceEquals(control, remoteControl) || !IsRemoteDesignerLoaded) return;
			realFrameTries++;
			SyncRemoteSelection(control.SelectedComponentNames.ToArray());
		}

		void RemoteSelectionChanged(object sender, EventArgs e)
		{
			statusNote.Clear();
			var component = RefreshPropertyPadFromSelection();
			if (component == null) {
				if (remoteControl?.SelectedComponentNames.Length == 0) {
					// Nothing is selected any more, as after a click beside the form. The host closes its menus.
					shellSelection.Select(Array.Empty<string>());
					outline.ClearSelection();
					System.Windows.Input.CommandManager.InvalidateRequerySuggested();
					SyncRemoteSelection(Array.Empty<string>());
				}
				return;
			}
			shellSelection.Select(remoteControl.SelectedComponentNames);
			// Design surface -> Document Outline: mirror the selection without re-triggering
			// the outline->surface path (same element, no-op anyway).
			outline.SelectNodeById(component.Name);
			System.Windows.Input.CommandManager.InvalidateRequerySuggested();
			// Last, because it re-renders: tell the child's real selection service, which is what
			// brings up the genuine ToolStrip/menu editing chrome in the returned frame.
			SyncRemoteSelection(remoteControl.SelectedComponentNames.ToArray());
		}

		public virtual void MergeFormChanges()
		{
			SD.AnalyticsMonitor.TrackFeature(typeof(FormsDesignerViewContent), "Save");
			if (this.HasLoadError || !IsRemoteDesignerLoaded) {
				AddInLog.Log.Debug("Forms designer: Cannot merge form changes because the designer is not loaded successfully or not loaded at all");
				return;
			} else if (this.DesignerCodeFile == null) {
				throw new InvalidOperationException("Cannot merge form changes without a designer code file.");
			}
			// Every edit brings the documents up to date before it counts as done, and a save waits for the edits under way
			// (IPendingEdits), so there is nothing to fetch here.
			hasUnmergedChanges = false;
		}

		static bool IsSource(DesignerSourceFileSnapshot edit) => !edit.Kind.Equals("Resource", StringComparison.OrdinalIgnoreCase);

		KeyValuePair<OpenedFile, IDocument> EditedSource(DesignerSourceFileSnapshot edit)
		{
			var file = hostFiles.Find(edit.FileName);
			return file != null && SourceFiles.FirstOrDefault(item => item.Key == file) is { Key: not null } source ? source
				: throw new InvalidOperationException("The WinForms designer host returned an edit for an unknown file: " + edit.FileName);
		}

		void ApplyRemoteSourceEdits(DesignerEditSet edits)
		{
			var step = FindStep(file => edits.Files.Where(IsSource).FirstOrDefault(edit => EditedSource(edit).Key == file)?.Text);
			foreach (var edit in edits.Files.Where(IsSource)) {
				var source = EditedSource(edit);
				if (!String.Equals(source.Value.Text, edit.Text, StringComparison.Ordinal)) {
					// Marks each affected OpenedFile dirty: a host edit can modify both Form1.Designer.cs and the
					// primary Form1.cs (for example when an Events-row double-click creates its handler), and
					// Ctrl+S / Save All must persist every changed source file, not only the designer document.
					EditSource(source.Key, edit.Text, step);
				}
			}
		}

		/// <param name="step">What the same edit does in the code of the design: Undo in the code editor takes both back.</param>
		void EditSource(OpenedFile file, string text, IDesignCodeStep step)
		{
			sourceCodeStorage.Edit(file, text);
			// No editor shows Form1.Designer.cs, so nothing else tells the language service of a control that was added or
			// renamed: the code in Form1.cs that names it would be reported as an error.
			SD.ParserService.ParseAsync(file.FileName, sourceCodeStorage[file].CreateSnapshot()).FireAndForget();
			// The Forms designer keeps its own source storage while the primary
			// code tab owns a separate AvalonEdit document. Keep the live editor in
			// sync too; otherwise saving Form1.cs after an event-handler generation
			// serializes its stale editor text and silently loses the new method.
			// It may also be shown beside the design, where it would keep the undone text.
			var editor = LiveEditor(file);
			if (editor == null || String.Equals(editor.Document.Text, text, StringComparison.Ordinal))
				return;
			using (editor.Document.OpenUndoGroup()) {
				EditorFileOperations.ReplaceText(editor, text);
				if (step != null && file != DesignerCodeFile && editor.Document is ICSharpCode.AvalonEdit.Document.TextDocument document)
					document.UndoStack.Push(new StepInDesign(this, step));
			}
		}

		/// <summary>The other half of a step in the code editor: the code of the design, which has the renamed control or the line of the new handler.</summary>
		sealed class StepInDesign(FormsDesignerViewContent designer, IDesignCodeStep step) : ICSharpCode.AvalonEdit.Document.IUndoableOperation
		{
			public void Undo() => designer.EditDesignerCode(step.Revert);
			public void Redo() => designer.EditDesignerCode(step.Apply);
		}

		void EditDesignerCode(Func<string, string> change)
		{
			if (disposing || DesignerCodeFile == null) return;
			foreach (var source in SourceFiles)
				if (source.Key == DesignerCodeFile) {
					var old = source.Value.Text;
					if (change(old) is not { } text || text == old) return;
					EditSource(source.Key, text, null);
					// Later, when the code editor is done with its step. A design that is not on the screen does it when it is shown.
					SD.MainThread.InvokeAsyncAndForget(() => {
						if (!disposing && IsRemoteDesignerLoaded && remoteControl.IsVisible)
							LoadRemoteDesigner();
					});
					return;
				}
		}

		/// <summary>The rename or the new handler that the new documents of an edit or a step make in the code of the design.</summary>
		IDesignCodeStep FindStep(Func<OpenedFile, string> newText)
		{
			foreach (var source in SourceFiles)
				if (source.Key == DesignerCodeFile)
					return newText(source.Key) is not { } text ? null : (IDesignCodeStep)ControlRename.Find(source.Value.Text, text) ?? HandlerLine.Find(source.Value.Text, text);
			return null;
		}

		/// <remarks>if lineNumber = 0 no jump is performed, but the active view content changes.</remarks>
		public void ShowSourceCode(int lineNumber = 0, int column = 1)
		{
			this.WorkbenchWindow.ActiveViewContent = this.PrimaryViewContent;
			if (lineNumber <= 0) return;
			ITextEditor editor = this.primaryViewContent.GetService<ITextEditor>();
			if (editor != null) {
				editor.JumpTo(lineNumber, column);
			}
		}

		/*
		public void ShowSourceCode(IComponent component, EventDescriptor edesc, string eventMethodName)
		{
			int position;
			string file;
			bool eventCreated = generator.InsertComponentEvent(component, edesc, eventMethodName, "", out file, out position);
			if (eventCreated) {
				if (FileUtility.IsEqualFileName(file, this.primaryViewContent.PrimaryFileName)) {
					ShowSourceCode(position);
				} else {
					FileService.JumpToFilePosition(file, position, 0);
				}
			}
		}

		public ICollection GetCompatibleMethods(EventDescriptor edesc)
		{
			return generator.GetCompatibleMethods(edesc);
		}
		*/

		public override void Dispose()
		{
			CustomToolboxCatalog.SelectionsChanged -= CustomToolboxSelectionsChanged;
			SharedToolbox.Instance.ItemInvoked -= ToolboxItemInvoked;
			projectReloaded.Dispose();
			SD.BuildService.BuildFinished -= OnBuildFinished;
			disposing = true;
			try {
				// base.Dispose() is called first because it may trigger a call
				// to SaveInternal which requires the designer to be loaded.
				base.Dispose();
			} finally {
				SD.FileService.FileRemoving -= this.FileServiceFileRemoving;
				foreach (var source in SourceFiles)
					source.Key.ReloadedFromDisk -= OnSourceReloaded;
				changedSources?.Stop();
				
				this.UnloadRemoteDesigner();
				
				this.resourceStore.Dispose();
				
				base.UserContent = null;
			}
		}

		protected void UpdatePropertyPad()
		{
			// The modern PropertyContainer (doc/technotes/ilspy.md docking replacement) only
			// tracks SelectedObject(s) - it has no equivalent of the old Host/SelectableObjects
			// pair, which fed a separate "pick any component in this designer" dropdown in the
			// SharpDevelop 4-era property grid toolbar. Forwarding the current selection (below)
			// is what actually drives the property grid; that dropdown is not ported. The remote
			// designer drives the pad via RemoteSelectionChanged; this method only serves as a
			// refresh hook for legacy consumers such as WixBinding.
			RefreshPropertyPadFromSelection();
		}

		bool propertyPadRefreshPending;

		void QueuePropertyPadRefresh()
		{
			if (propertyPadRefreshPending || remoteControl == null) return;
			propertyPadRefreshPending = true;
			remoteControl.Dispatcher.BeginInvoke(new Action(() => {
				propertyPadRefreshPending = false;
				// A pending descriptor refresh may outlive a close/disconnect. Do not repopulate
				// the shared pad with an orphaned proxy after the design surface has gone away.
				if (disposing || remoteControl == null) return;
				UpdatePropertyPad();
			}), System.Windows.Threading.DispatcherPriority.Background);
		}

		DesignerComponentInfo? RefreshPropertyPadFromSelection()
		{
			if (remoteControl == null || String.IsNullOrEmpty(remoteControl.SelectedComponentName)) {
				propertyContainer.Clear();
				return null;
			}
			var component = RemoteDesignerState?.Components.FirstOrDefault(item => item.Name == remoteControl.SelectedComponentName);
			if (component == null) {
				propertyContainer.Clear();
				return null;
			}
			var proxies = remoteControl.SelectedComponentNames
				.Select(name => RemoteDesignerState?.Components.FirstOrDefault(item => item.Name == name))
				.Where(item => item != null)
				.Select(item => (object)new RemoteComponentPropertyProxy(this, item!))
				.ToArray();
			propertyContainer.SelectedObject = proxies.Length > 1 ? new DesignerMultiPropertyAdapter(proxies) : proxies.FirstOrDefault();
			System.Windows.Input.CommandManager.InvalidateRequerySuggested();
			return component;
		}

		void CommitFromPropertyPad(System.Threading.Tasks.Task edit, Action undo)
		{
			ReportRemoteErrors(CommitAsync());

			async System.Threading.Tasks.Task CommitAsync()
			{
				try {
					await edit;
				} catch {
					undo();
					QueuePropertyPadRefresh();
					throw;
				}
			}
		}

		/// <param name="show">For a double click. Who types or chooses a name stays in the pad.</param>
		void BindEventFromPropertyPad(string componentName, DesignerEventInfo remoteEvent, string handlerName, bool show)
		{
			var old = remoteEvent.Handler;
			var edit = SetRemoteEventAsync(componentName, remoteEvent.Name, handlerName, show);
			remoteEvent.Handler = handlerName;
			CommitFromPropertyPad(edit, () => remoteEvent.Handler = old);
		}

		sealed partial class RemoteComponentPropertyProxy : ICustomTypeDescriptor, IPropertyGridEventSource, IEventBindingHost, IAsyncResourceImageEditorHost, IItemsCollectionEditorHost, IAsyncItemsCollectionEditorHost, IImageListEditorHost, IFormsComponentRow, IBrushEditorHost, IGroupedEdits
		{
			readonly FormsDesignerViewContent owner;
			string name;
			string text;
			int x;
			int y;
			int width;
			int height;
			readonly List<DesignerPropertyInfo> remoteProperties;
			readonly List<DesignerEventInfo> remoteEvents;

			public RemoteComponentPropertyProxy(FormsDesignerViewContent owner, DesignerComponentInfo component)
			{
				this.owner = owner;
				name = component.Name;
				ComponentType = component.Type;
				text = component.Text;
				x = component.X;
				y = component.Y;
				width = component.Width;
				height = component.Height;
				remoteProperties = component.Properties ?? new List<DesignerPropertyInfo>();
				remoteEvents = component.Events ?? new List<DesignerEventInfo>();
			}

			FormsDesignerViewContent IFormsComponentRow.View => owner;
			IDisposable IGroupedEdits.BeginGroup() => owner.BeginEditGroup();

			[Category("Design")]
			public string Name {
				get => name;
				set {
					var oldName = name;
					Commit(owner.RenameRemoteComponentAsync(name, value), () => name = oldName);
					name = value;
				}
			}

			[Category("Design"), ReadOnly(true)]
			public string ComponentType { get; }

			[Category("Appearance")]
			public string Text {
				get => text;
				set {
					owner.SetRemoteProperty(name, nameof(Text), value ?? "");
					text = value ?? "";
				}
			}

			[Category("Layout")]
			public int X { get => x; set { var old = x; Commit(owner.SetRemoteBoundsAsync(name, value, y, width, height), () => x = old); x = value; } }

			[Category("Layout")]
			public int Y { get => y; set { var old = y; Commit(owner.SetRemoteBoundsAsync(name, x, value, width, height), () => y = old); y = value; } }

			[Category("Layout")]
			public int Width { get => width; set { var old = width; Commit(owner.SetRemoteBoundsAsync(name, x, y, value, height), () => width = old); width = value; } }

			[Category("Layout")]
			public int Height { get => height; set { var old = height; Commit(owner.SetRemoteBoundsAsync(name, x, y, width, value), () => height = old); height = value; } }

			/// <summary>The grid shows the new value at once; a refused edit takes it back and is reported.</summary>
			void Commit(System.Threading.Tasks.Task edit, Action undo) => owner.CommitFromPropertyPad(edit, undo);

			AttributeCollection ICustomTypeDescriptor.GetAttributes() => AttributeCollection.Empty;
			string ICustomTypeDescriptor.GetClassName() => ComponentType;
			string ICustomTypeDescriptor.GetComponentName() => Name;
			TypeConverter ICustomTypeDescriptor.GetConverter() => new TypeConverter();
			EventDescriptor ICustomTypeDescriptor.GetDefaultEvent() => null;
			PropertyDescriptor ICustomTypeDescriptor.GetDefaultProperty() => null;
			object ICustomTypeDescriptor.GetEditor(Type editorBaseType) => null;
			EventDescriptorCollection ICustomTypeDescriptor.GetEvents() => GetRemoteEventDescriptors();
			EventDescriptorCollection ICustomTypeDescriptor.GetEvents(Attribute[] attributes) => GetRemoteEventDescriptors();
			PropertyDescriptorCollection ICustomTypeDescriptor.GetProperties() => GetRemotePropertyDescriptors();
			PropertyDescriptorCollection ICustomTypeDescriptor.GetProperties(Attribute[] attributes) => GetRemotePropertyDescriptors();
			object ICustomTypeDescriptor.GetPropertyOwner(PropertyDescriptor pd) => this;

			// IPropertyGridEventSource: handler names live in the out-of-process host, so the
			// Events view reads and writes them through the designer RPC instead of in-memory.
			string IPropertyGridEventSource.GetEventHandler(string eventName)
				=> remoteEvents.FirstOrDefault(item => item.Name == eventName)?.Handler ?? "";

			void IPropertyGridEventSource.SetEventHandler(string eventName, string handlerName)
			{
				var remoteEvent = remoteEvents.FirstOrDefault(item => item.Name == eventName);
				if (remoteEvent == null) return;
				owner.BindEventFromPropertyPad(name, remoteEvent, handlerName ?? "", show: false);
			}

			// IEventBindingHost: VS-style double-click on an Events row creates the conventional
			// <component>_<event> handler, binds it, and persists through the host session.
			void IEventBindingHost.BindEvent(string eventName)
			{
				var remoteEvent = remoteEvents.FirstOrDefault(item => item.Name == eventName);
				if (remoteEvent == null) return;
				if (!String.IsNullOrEmpty(remoteEvent.Handler)) {
					owner.JumpToHandler(remoteEvent.Handler);
					return;
				}
				var handlerName = name.Replace('.', '_') + "_" + eventName;
				owner.BindEventFromPropertyPad(name, remoteEvent, handlerName, show: true);
			}

			void IItemsCollectionEditorHost.SetItems(string propertyName, IReadOnlyList<DesignerCollectionItemEdit> items)
			{
				_ = ((IAsyncItemsCollectionEditorHost)this).SetItemsAsync(propertyName, items);
			}

			async System.Threading.Tasks.Task IAsyncItemsCollectionEditorHost.SetItemsAsync(string propertyName, IReadOnlyList<DesignerCollectionItemEdit> items)
			{
				if (!remoteProperties.Any(item => String.Equals(item.Name, propertyName, StringComparison.Ordinal)
					&& String.Equals(item.EditorKind, "ItemsCollection", StringComparison.Ordinal)))
					throw new InvalidOperationException("This property is not an editable items collection.");
				// Items, TreeView.Nodes and ListView.Columns are live collections rewritten as Add/AddRange (design/set-items);
				// any other list row is a string[] property assigned as a whole.
				var outcome = propertyName is "Items" or "Nodes" or "Columns" or "TabPages"
					? await owner.SetRemoteItemsAsync(name, items, propertyName)
					: await owner.SetRemoteStringArrayAsync(name, propertyName, items.Select(item => item.Text ?? "").ToList());
				if (!outcome.Accepted)
					throw new FormsDesignerLoadException(outcome.Error ?? "The WinForms designer rejected the items edit.");
			}

			System.Threading.Tasks.Task IImageListEditorHost.SetImageListAsync(string propertyName, IReadOnlyList<DesignerImageListEntry> images, string imageSize, string colorDepth)
			{
				var imageListProperty = remoteProperties.SingleOrDefault(item => String.Equals(item.Name, propertyName, StringComparison.Ordinal)
					&& String.Equals(item.EditorKind, "ImageListImages", StringComparison.Ordinal));
				if (imageListProperty == null)
					throw new InvalidOperationException("This property is not an editable image list.");
				return owner.SetRemoteImageListAsync(name, propertyName, images, imageSize, colorDepth);
			}

			async System.Threading.Tasks.Task<IImageListProperty> IImageListEditorHost.GetCurrentImageListAsync(string propertyName)
				=> await owner.GetRemoteImageListAsync(name, propertyName);

			System.Threading.Tasks.Task IAsyncResourceImageEditorHost.ReplaceResourceImageAsync(string propertyName, byte[] imageBytes)
			{
				var imageProperty = remoteProperties.SingleOrDefault(item => String.Equals(item.Name, propertyName, StringComparison.Ordinal)
					&& String.Equals(item.EditorKind, "ResourceImage", StringComparison.Ordinal));
				if (imageProperty == null)
					throw new InvalidOperationException("This property is not an editable resource image.");
				return owner.OwnResource(imageProperty) == null ? owner.CreateRemoteResourceImageAsync(name, imageProperty, imageBytes)
					: owner.ReplaceRemoteResourceImageAsync(name, imageProperty, imageBytes);
			}

			IReadOnlyList<ProjectImage> IAsyncResourceImageEditorHost.ProjectImages(string propertyName)
				=> owner.ProjectImages(remoteProperties.FirstOrDefault(item => item.Name == propertyName)?.TypeName ?? "");

			System.Threading.Tasks.Task IAsyncResourceImageEditorHost.SetProjectImageAsync(string propertyName, string expression)
				=> owner.SetRemoteProjectImageAsync(name, propertyName, expression);

			System.Threading.Tasks.Task IAsyncResourceImageEditorHost.CreateResourceImageAsync(string propertyName, byte[] imageBytes)
			{
				var imageProperty = remoteProperties.SingleOrDefault(item => String.Equals(item.Name, propertyName, StringComparison.Ordinal)
					&& String.IsNullOrEmpty(item.ResourceFileName) && item.TypeName is "System.Drawing.Image" or "System.Drawing.Bitmap" or "System.Drawing.Icon");
				if (imageProperty == null) throw new InvalidOperationException("This property cannot create a resource image.");
				return owner.CreateRemoteResourceImageAsync(name, imageProperty, imageBytes);
			}

			void IBrushEditorHost.SetBrush(string propertyName, DesignerBrushInfo brush) => owner.SetRemoteProperty(name, propertyName, FormsColors.ToText(brush));

			PropertyDescriptorCollection GetRemotePropertyDescriptors()
			{
				// Text used to be a fixed CLR descriptor like X/Y/Width/Height. Unlike bounds,
				// though, it has ordinary source-serialization semantics, including ResetValue.
				// Let the remote descriptor represent it so the Properties pad can expose the
				// authored-value reset affordance instead of permanently treating Text as a CLR
				// property with no reset contract.
				var descriptors = TypeDescriptor.GetProperties(typeof(RemoteComponentPropertyProxy)).Cast<PropertyDescriptor>()
					.Where(item => item.Name != nameof(Text)).ToList();
				var fixedNames = new HashSet<string>(descriptors.Select(item => item.Name), StringComparer.Ordinal);
				var rows = owner.WithSettings(name, remoteProperties).ToList();
				// "FlatAppearance.BorderSize" is a row below "FlatAppearance".
				var parts = rows.Where(item => item.Name.Contains('.')).ToList();
				foreach (var property in rows.Where(item => !fixedNames.Contains(item.Name) && !item.Name.Contains('.')))
					descriptors.Add(DescriptorOf(owner, name, property, parts));
				if (remoteProperties.Any(item => item.Name == LocalizableProperty))
					descriptors.Add(new RemotePropertyDescriptor(owner, name, owner.DescribeLanguage()));
				return new PropertyDescriptorCollection(descriptors.ToArray(), true);
			}

			// The WinForms events live in the dedicated Events view (TypeDescriptor.GetEvents),
			// not in the property list - unlike the legacy in-process adapter, which used to
			// surface them as an "Events" property category.
			EventDescriptorCollection GetRemoteEventDescriptors()
			{
				var descriptors = new EventDescriptor[remoteEvents.Count];
				for (var i = 0; i < remoteEvents.Count; i++)
					descriptors[i] = new RemoteEventDescriptor(owner, name, remoteEvents[i]);
				return new EventDescriptorCollection(descriptors, true);
			}
		}

		/// <param name="parts">The rows of the component that stand below others.</param>
		static PropertyDescriptor DescriptorOf(FormsDesignerViewContent owner, string componentName, DesignerPropertyInfo property, List<DesignerPropertyInfo> parts)
			=> parts.Where(item => item.Name.StartsWith(property.Name + ".", StringComparison.Ordinal)).ToList() is { Count: > 0 } own
				? new RemotePartDescriptor(owner, componentName, property, own)
				: IsColor(property) ? new RemoteColorDescriptor(owner, componentName, property) : new RemotePropertyDescriptor(owner, componentName, property);

		/// <summary>The row of an object that a component has, such as the FlatAppearance of a button. It opens to the rows of that object.</summary>
		sealed class RemotePartDescriptor(FormsDesignerViewContent owner, string componentName, DesignerPropertyInfo part, List<DesignerPropertyInfo> properties)
			: PropertyDescriptor(part.Name.Substring(part.Name.LastIndexOf('.') + 1), new Attribute[] { new CategoryAttribute(part.Category), new DescriptionAttribute(part.Description ?? ""), new ReadOnlyAttribute(true),
				new Xceed.Wpf.Toolkit.PropertyGrid.Attributes.ExpandableObjectAttribute() })
		{
			readonly RemotePartProxy value = new(owner, componentName, part, properties);

			public override Type ComponentType => typeof(RemoteComponentPropertyProxy);
			// The grid shows an object as its text.
			public override Type PropertyType => typeof(object);
			public override bool IsReadOnly => true;
			public override object GetValue(object component) => value;
			public override void SetValue(object component, object newValue) { }
			public override bool CanResetValue(object component) => false;
			public override void ResetValue(object component) { }
			public override bool ShouldSerializeValue(object component) => false;
		}

		/// <summary>What the rows below such a row belong to.</summary>
		sealed class RemotePartProxy : CustomTypeDescriptor, IBrushEditorHost, IFormsComponentRow, IGroupedEdits
		{
			readonly FormsDesignerViewContent owner;
			readonly string componentName;
			readonly DesignerPropertyInfo part;
			readonly PropertyDescriptorCollection descriptors;

			public RemotePartProxy(FormsDesignerViewContent owner, string componentName, DesignerPropertyInfo part, List<DesignerPropertyInfo> properties)
			{
				(this.owner, this.componentName, this.part) = (owner, componentName, part);
				descriptors = new PropertyDescriptorCollection(properties.Where(property => property.Name.LastIndexOf('.') == part.Name.Length)
					.Select(property => DescriptorOf(owner, componentName, property, properties)).ToArray(), true);
			}

			public override PropertyDescriptorCollection GetProperties() => descriptors;
			public override PropertyDescriptorCollection GetProperties(Attribute[] attributes) => descriptors;
			public override object GetPropertyOwner(PropertyDescriptor pd) => this;
			public override TypeConverter GetConverter() => new TypeConverter();
			public override string GetClassName() => part.TypeName;
			public override string GetComponentName() => componentName + "." + part.Name;

			FormsDesignerViewContent IFormsComponentRow.View => owner;
			string IFormsComponentRow.Name => componentName;
			IDisposable IGroupedEdits.BeginGroup() => owner.BeginEditGroup();
			void IBrushEditorHost.SetBrush(string propertyName, DesignerBrushInfo brush)
				=> owner.SetRemoteProperty(componentName, part.Name + "." + propertyName, FormsColors.ToText(brush));

			public override string ToString() => part.Value;
		}

		sealed class RemoteEventDescriptor : EventDescriptor, IPropertyGridEventTypeName
		{
			readonly FormsDesignerViewContent owner;
			readonly string componentName;
			readonly DesignerEventInfo remoteEvent;

			public RemoteEventDescriptor(FormsDesignerViewContent owner, string componentName, DesignerEventInfo remoteEvent)
				: base(remoteEvent.Name, new Attribute[] { new CategoryAttribute(String.IsNullOrEmpty(remoteEvent.Category) ? "Events" : remoteEvent.Category) })
			{
				this.owner = owner;
				this.componentName = componentName;
				this.remoteEvent = remoteEvent;
			}

			public override string DisplayName => remoteEvent.Name;
			public override string Description => remoteEvent.HandlerTypeName;
			public override Type ComponentType => typeof(RemoteComponentPropertyProxy);
			public override Type EventType => typeof(EventHandler);
			public override bool IsMulticast => true;

			/// <summary>The delegate type reported by the out-of-process host for this event.</summary>
			public string HandlerTypeName => String.IsNullOrEmpty(remoteEvent.HandlerTypeName) ? "EventHandler" : remoteEvent.HandlerTypeName;

			public override void AddEventHandler(object component, Delegate handler)
				=> SetHandlerName(handler?.Method.Name ?? "");

			public override void RemoveEventHandler(object component, Delegate handler)
				=> SetHandlerName("");

			void SetHandlerName(string handlerName)
			{
				owner.BindEventFromPropertyPad(componentName, remoteEvent, handlerName, show: false);
			}
		}

		static bool IsColor(DesignerPropertyInfo property)
			=> property.TypeName == "System.Drawing.Color" && String.IsNullOrEmpty(property.EditorKind) && !DesignerPropertySemantics.IsReadOnly(property);

		sealed class RemoteColorDescriptor(FormsDesignerViewContent owner, string componentName, DesignerPropertyInfo property)
			: RemotePropertyDescriptor(owner, componentName, property), IBrushProperty
		{
			DesignerBrushInfo IBrushProperty.Brush => FormsColors.ToBrush(GetValue(null) as string);
			IReadOnlyList<string> IBrushProperty.BrushResourceKeys => FormsColors.Names;
			IReadOnlyList<NamedBrushColor> IBrushProperty.NamedColors => FormsColors.Named;
			BrushKinds IBrushProperty.Kinds => BrushKinds.Solid | BrushKinds.Resource;
		}

		class RemotePropertyDescriptor : PropertyDescriptor, IResourceImageProperty, IItemsCollectionProperty, IImageListProperty, ISuggestedValuesProperty
		{
			readonly FormsDesignerViewContent owner;
			readonly string componentName;
			readonly DesignerPropertyInfo property;
			readonly Type propertyType;
			// The host's value, or the one that was sent to it. The snapshot stays what the host accepted, so that a refused edit
			// shows the old value again.
			string value;
			bool isNull;

			public RemotePropertyDescriptor(FormsDesignerViewContent owner, string componentName, DesignerPropertyInfo property)
				// The grid binds to the name, which a "." would make a path.
				: base(property.Name.Substring(property.Name.LastIndexOf('.') + 1), CreateAttributes(owner, property))
			{
				this.owner = owner;
				this.componentName = componentName;
				this.property = property;
				var pending = owner.pendingPropertyValues.Find(name => name == componentName, property.Name);
				(value, isNull) = (pending ?? property.Value, pending == null && property.IsNull);
				propertyType = property.Kind == "Enum" ? typeof(string) : property.TypeName switch {
					"System.Boolean" => typeof(bool), "System.Byte" => typeof(byte), "System.Int16" => typeof(short),
					"System.Int32" => typeof(int), "System.Int64" => typeof(long), "System.Single" => typeof(float),
					"System.Double" => typeof(double), "System.Decimal" => typeof(decimal), _ => typeof(string)
				};
			}

			static Attribute[] CreateAttributes(FormsDesignerViewContent owner, DesignerPropertyInfo property)
			{
				var isPart = property.Name.Contains('.');
				var attributes = new List<Attribute> { isPart ? CategoryAttribute.Default : new CategoryAttribute(property.Category), new DescriptionAttribute(property.Description ?? ""), new ReadOnlyAttribute(IsProtocolReadOnly(property)) };
				if ((property.Kind == "Enum" || String.Equals(property.EditorKind, "ComponentReference", StringComparison.Ordinal))
					&& property.AllowedValues.Count > 0 && !property.IsFlags)
					attributes.Add(new TypeConverterAttribute(typeof(RemoteEnumConverter)));
				if (String.Equals(property.EditorKind, "ResourceImage", StringComparison.Ordinal) || owner.CanCreateRemoteResourceImage(property))
					attributes.Add(new EditorAttribute(typeof(ResourceImagePropertyEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				// A component can have other fonts beside its own, which keep their rows.
				if (property.Name == "Font" && property.TypeName == "System.Drawing.Font" && !IsProtocolReadOnly(property))
					attributes.Add(new TextPartAttribute(TextPart.Font));
				if (LayoutPartOf(property) is { } layoutPart)
					attributes.Add(new LayoutPartAttribute(layoutPart) { WholeNumbers = true });
				// Read-only to generic editing; the "…" editor commits the whole list.
				if (property.EditorKind == SettingsEditorKind)
					attributes.Add(new EditorAttribute(typeof(SettingsBindingEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (FormatEditorFor(property) is { } formatEditor)
					attributes.Add(new EditorAttribute(formatEditor, typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (String.Equals(property.EditorKind, "ItemsCollection", StringComparison.Ordinal))
					attributes.Add(new EditorAttribute(typeof(FormsItemsCollectionEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (String.Equals(property.EditorKind, "RichText", StringComparison.Ordinal))
					attributes.Add(new EditorAttribute(typeof(FormsRichTextEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (String.Equals(property.EditorKind, "ImageListImages", StringComparison.Ordinal))
					attributes.Add(new EditorAttribute(typeof(FormsImageListEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (!IsProtocolReadOnly(property) && property.TypeName == "System.Drawing.Font")
					attributes.Add(new EditorAttribute(typeof(FormsFontEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (!IsProtocolReadOnly(property) && property.TypeName == "System.Windows.Forms.Padding")
					attributes.Add(new EditorAttribute(typeof(FormsPaddingEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				else if (IsColor(property))
					attributes.Add(new EditorAttribute(typeof(FormsColorEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				// "Top, Left" is none of the listed values, and the names of types are only suggestions: both can be typed, too.
				else if (!IsProtocolReadOnly(property) && String.IsNullOrEmpty(property.EditorKind) && SuggestionsOf(property).Count > 0)
					attributes.Add(new EditorAttribute(typeof(ContributedSuggestionEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
				return attributes.ToArray();
			}

			// A row with an editor of its own, a value bound to a setting for one, keeps it.
			static LayoutPart? LayoutPartOf(DesignerPropertyInfo property) => !String.IsNullOrEmpty(property.EditorKind) ? null : (property.Name, property.TypeName) switch {
				("Location", "System.Drawing.Point") => LayoutPart.Location,
				("Size", "System.Drawing.Size") => LayoutPart.Size,
				("Margin", "System.Windows.Forms.Padding") => LayoutPart.Margin,
				("Padding", "System.Windows.Forms.Padding") => LayoutPart.Padding,
				_ => null
			};

			// The DDP Kind is a contract, not merely a presentation hint.  A generic
			// Properties pad must never submit an opaque display token (for example an
			// image resource's "[binary]") if a host accidentally omitted IsReadOnly.
			// Keep this equivalent to the WPF remote-property adapter.
			static bool IsProtocolReadOnly(DesignerPropertyInfo property)
				=> DesignerPropertySemantics.IsReadOnly(property);

			internal IReadOnlyList<string> AllowedValues => property.AllowedValues;
			static IReadOnlyList<string> SuggestionsOf(DesignerPropertyInfo property) => property.IsFlags ? property.AllowedValues : property.SuggestedValues;
			System.Threading.Tasks.Task<IReadOnlyList<string>> ISuggestedValuesProperty.LoadSuggestionsAsync() => System.Threading.Tasks.Task.FromResult(SuggestionsOf(property));
			string IResourceImageProperty.EditorKind => property.EditorKind;
			IReadOnlyList<string> IItemsCollectionProperty.CollectionItems => property.CollectionItems;
			IReadOnlyList<string> IItemsCollectionProperty.CollectionItemKinds => Array.Empty<string>();
			bool IItemsCollectionProperty.SupportsDataGridColumnKinds => false;
			IReadOnlyList<DesignerImageListEntry> IImageListProperty.Images => property.ImageListImages;
			string IImageListProperty.ImageSize => property.ImageListSize;
			string IImageListProperty.ColorDepth => property.ImageListColorDepth;
			string IResourceImageProperty.TypeName => property.TypeName;
			string IResourceImageProperty.ResourceFileName => property.ResourceFileName;
			string IResourceImageProperty.ResourceKey => property.ResourceKey;

			public override Type ComponentType => typeof(RemoteComponentPropertyProxy);
			public override string DisplayName => DesignerText.Name(property);
			public override bool IsReadOnly => IsProtocolReadOnly(property);
			public override Type PropertyType => propertyType;
			public override bool CanResetValue(object component) => property.ShouldSerialize && !IsReadOnly;
			public override object GetValue(object component)
			{
				if (isNull) return null;
				if (propertyType == typeof(string)) return property.Kind == "Collection" ? DesignerText.Value(property) : value;
				return Convert.ChangeType(value, propertyType, System.Globalization.CultureInfo.InvariantCulture);
			}
			public override void ResetValue(object component)
			{
				if (!CanResetValue(component)) return;
				owner.ResetRemoteProperty(componentName, property.Name);
				property.ShouldSerialize = false;
				OnValueChanged(component, EventArgs.Empty);
			}
			public override void SetValue(object component, object newValue)
			{
				if (IsReadOnly) return;
				var serialized = Convert.ToString(newValue, System.Globalization.CultureInfo.InvariantCulture) ?? "";
				owner.SetRemoteProperty(componentName, property.Name, serialized);
				value = serialized;
				isNull = newValue == null;
				OnValueChanged(component, EventArgs.Empty);
			}
			public override bool ShouldSerializeValue(object component) => property.ShouldSerialize;
		}

		sealed class RemoteEnumConverter : StringConverter
		{
			public override bool GetStandardValuesSupported(ITypeDescriptorContext context)
				=> context?.PropertyDescriptor is RemotePropertyDescriptor;
			public override bool GetStandardValuesExclusive(ITypeDescriptorContext context)
				=> context?.PropertyDescriptor is RemotePropertyDescriptor;
			public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext context)
				=> new((context?.PropertyDescriptor as RemotePropertyDescriptor)?.AllowedValues.ToArray() ?? Array.Empty<string>());
		}

		/// <summary>The menu commands, such as Undo, go to the form without a click on it. A box in it that already has the keyboard keeps it.</summary>
		public override object InitiallyFocusedControl => remoteControl is { IsKeyboardFocusWithin: false } ? remoteControl : null;

		#region IUndoHandler implementation
		public bool EnableUndo {
			get {
					return commands.CanExecute("Undo");
			}
		}
		public bool EnableRedo {
			get {
					return commands.CanExecute("Redo");
			}
		}
			public virtual void Undo() => commands.Execute("Undo");
			/// <summary>Whether the command actually ran. It does not while the designer is (re)loading or has
			/// nothing to undo; <see cref="Undo"/> ignores that, as a menu command is simply disabled then.</summary>
			public async System.Threading.Tasks.Task<bool> TryUndoAsync() => commands.CanExecute("Undo") && await UndoRemoteAsync();
			System.Threading.Tasks.Task<bool> UndoRemoteAsync() => StepHistoryAsync(isRedo: false);

			public virtual void Redo() => commands.Execute("Redo");
			public async System.Threading.Tasks.Task<bool> TryRedoAsync() => commands.CanExecute("Redo") && await RedoRemoteAsync();
			System.Threading.Tasks.Task<bool> RedoRemoteAsync() => StepHistoryAsync(isRedo: true);

			async System.Threading.Tasks.Task<bool> StepHistoryAsync(bool isRedo)
			{
				var done = false;
				await RunRemoteEditAsync(async () => {
					// The step before this one may have taken the last entry.
					if (!IsRemoteDesignerLoaded) return RemoteDesignerState;
					var before = CaptureRemoteDocuments();
					if (remoteHistory.Next(isRedo, before) is not { } target) return RemoteDesignerState;
					var components = RemoteDesignerState.Components.ToArray();
					var state = await RestoreRemoteDocumentsAsync(target);
					remoteHistory.Step(isRedo, before, lastLoadedDocuments);
					ApplyRestoredRemoteState(state);
					if (FormsSelection.Restored(components, state.Components) is { Length: > 0 } restored)
						remoteControl.SelectComponents(restored);
					else
						SelectFormWithoutSelection();
					done = true;
					return state;
				});
				return done;
			}

			void ApplyRestoredRemoteState(DesignerSessionState state)
			{
				remoteControl.Show(state);
				QueuePropertyPadRefresh();
				UpdateOutline(state);
				MakeDirty();
			}
		#endregion

		#region IClipboardHandler implementation
		/// <summary>Whether the selection is something the user may remove or duplicate. The rule
		/// itself lives in <see cref="DesignerContextMenuPolicy.IsRemovable"/>, where it is unit
		/// tested - it was wrong once, in four places at the same time.</summary>
		bool SelectionIsRemovable => IsRemoteDesignerLoaded && SelectedRemoteComponents().Count > 0;

		/// <summary>The Edit-menu decision, made by the same function every designer's context menu uses
		/// (<see cref="DesignerStandardCommands.CanExecute"/>): nothing is enabled without a loaded designer, Paste needs something on
		/// the designer's clipboard, and Cut/Copy/Delete need a selection the user may remove (<see cref="SelectionIsRemovable"/> counts
		/// as one selected element; the root, which owns the surface, counts as none).</summary>
		bool CanExecuteEditCommand(string command)
			=> DesignerStandardCommands.CanExecute(command,
				new DesignerStandardCommands.Context(IsRemoteDesignerLoaded, SelectionIsRemovable ? 1 : 0, ComponentClipboard.HasComponents,
					HasDesignPoint: false, Sibling: null, SharesOneParent: false, SelectedHasChildren: false),
				System.Array.Empty<string>(), _ => false);

		public bool EnableCut {
			get { return CanExecuteEditCommand("cut"); }
		}

		public bool EnableCopy {
			get { return CanExecuteEditCommand("copy"); }
		}

		public bool EnablePaste {
			get { return CanExecuteEditCommand("paste"); }
		}

		public bool EnableDelete {
			get { return CanExecuteEditCommand("delete"); }
		}

		public bool EnableSelectAll {
			get {
				return IsRemoteDesignerLoaded;
			}
		}

		public void Cut()
		{
			var selected = SelectedRemoteComponents();
			if (selected.Count == 0) return;
			ComponentClipboard.Set(TakeCopy(selected));
			ReportRemoteErrors(DeleteRemoteComponentsAsync(selected));
		}

		public void Copy()
		{
			var selected = SelectedRemoteComponents();
			if (selected.Count > 0)
				ComponentClipboard.Set(TakeCopy(selected));
		}

		CopiedComponents TakeCopy(List<DesignerComponentInfo> selected)
		{
			var resources = ResourcesForHost().Select(ReadResourceBytes).ToList();
			var form = RemoteDesignerState.Components.FirstOrDefault(component => String.IsNullOrEmpty(component.Parent) && component.IsControl && !component.IsTrayComponent)?.Name ?? "";
			return CopiedComponents.Take(RemoteDesignerState, selected.Select(component => component.Name))
				.WithBindings(DesignerCodeFileDocument.Text, IsVisualBasicForm, SettingBindings())
				.WithResources(RemoteDesignerState, DesignerCodeFileDocument.Text, resources, ProjectResourceTest())
				.WithCode(RemoteDesignerState, DesignerCodeFileDocument.Text, form, DesignerCodeFile.FileName.ToString(), resources);
		}

		/// <summary>Tells whether code reads a resource of this form's project.</summary>
		Func<string, bool> ProjectResourceTest()
		{
			var classes = ProjectResourceClasses(GetProjectForFile()).Where(type => !type.IsSettings).ToList();
			return code => classes.Any(type => type.MemberOf(code) != null);
		}

		public void Paste()
		{
			if (ComponentClipboard.Get() is { } copied)
				ReportRemoteErrors(PasteRemoteComponentsAsync(copied));
		}

		/// <summary>Adds the copied components where <see cref="PastePlace"/> says, in one undo step, and selects them. What this form cannot
		/// take, such as a control of an assembly that its project does not reference, is left out with what it holds, and the user is told.</summary>
		async System.Threading.Tasks.Task PasteRemoteComponentsAsync(CopiedComponents copied)
		{
			var refused = new List<string>();
			var pasted = new List<string>();
			var selected = remoteControl?.SelectedComponentName;
			// Before the edit, which must find the same files at its end. It is only written when something is in it.
			if (copied.HasResources) resourceStore.GetOrCreateNeutralResource();
			await ExecuteRemoteEditAsync(async () => {
				var client = remoteClient;
				var latest = RemoteDesignerState;
				var root = latest.Components.First(component => String.IsNullOrEmpty(component.Parent) && component.IsControl && !component.IsTrayComponent).Name;
				var copies = copied.Items.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
				var names = copied.NewNames(UsedRemoteNames(latest), IsVisualBasicForm);
				var added = new HashSet<string>(StringComparer.Ordinal);
				var closed = PastePlace.Closed(latest, copied);
				var places = copied.Items.Where(item => !copies.Contains(item.Parent)).ToDictionary(item => item.Name, item => PastePlace.Container(latest, item, selected, closed) ?? root);
				var controls = copied.Items.Where(item => item.IsControl && item.Type != "System.Windows.Forms.TabPage" && places.ContainsKey(item.Name)).ToList();
				var offset = controls.Count == 0 ? (X: 0, Y: 0) : PastePlace.Offset(latest, controls, places[controls[0].Name]);
				Exception firstError = null;
				foreach (var item in copied.Items) {
					var isTop = !copies.Contains(item.Parent);
					if (!isTop && !added.Contains(item.Parent)) continue; // its container was refused
					var name = names[item.Name];
					var parent = isTop ? places[item.Name] : names[item.Parent];
					var isTabPage = item.Type == "System.Windows.Forms.TabPage";
					try {
						var (x, y) = isTop ? (item.X + offset.X, item.Y + offset.Y) : (item.X, item.Y);
						if (FormsDropContainer.IsPanelOfAnother(name)) {
							// The panel came with its container.
							if (latest.Components.All(component => component.Name != name)) throw new FormsDesignerLoadException(name + " is not there.");
						} else if (StripOf(latest, item, parent) is { } strip)
							latest = Accepted(await client.AddToolStripItemAsync(remoteDocumentVersion, strip, item.Type, strip == parent ? "" : parent, name,
								System.Threading.CancellationToken.None));
						else {
							latest = Accepted(await client.AddElementAsync(remoteDocumentVersion, parent, new DesignerToolboxItemInfo { TypeName = item.Type }, name,
								x, y, null, System.Threading.CancellationToken.None));
							// Before the children come: anchored ones keep their distance to the edges of the size there is.
							if (item.IsControl && !isTabPage && item.Width > 0 && item.Height > 0
								&& latest.Components.First(component => component.Name == name) is var fresh && (fresh.Width != item.Width || fresh.Height != item.Height))
								latest = Accepted(await client.SetBoundsAsync(remoteDocumentVersion, name, x, y, item.Width, item.Height, System.Threading.CancellationToken.None));
						}
					} catch (Exception exception) when (exception is not OperationCanceledException && client.IsAlive) {
						AddInLog.Log.Warn("Forms designer: " + item.Type + " was not pasted: " + exception.Message);
						firstError ??= exception;
						refused.Add(item.Name);
						if (latest.Components.All(component => component.Name != name)) continue;
					}
					added.Add(item.Name);
					if (isTop) pasted.Add(name);
					// A new button has its name as its text; the copied one may have none.
					if (item.Properties.All(property => property.Name != "Text") && latest.Components.First(component => component.Name == name)
						.Properties.Any(property => property.Name == "Text" && property.Value == name))
						latest = Accepted(await client.ResetPropertyAsync(remoteDocumentVersion, name, "Text", System.Threading.CancellationToken.None));
					foreach (var property in item.Properties.Where(property => CopiedComponents.DataOrder(property.Name) == null && !(isTop && property.Name == "TabIndex")))
						await SetAsync(name, property.Name, property.Value);
				}
				if (added.Count == 0) throw firstError ?? new FormsDesignerLoadException("There is nothing to paste.");
				foreach (var (name, tabIndex) in PastePlace.TabIndexes(latest, copied.Items.Where(item => added.Contains(item.Name) && !copies.Contains(item.Parent)).Select(item => (item, names[item.Name])).ToList()))
					await SetAsync(name, "TabIndex", tabIndex);
				// In front of the originals, the first one last, so that the copies keep their order, those in a copied container too.
				foreach (var item in copied.Items.Where(item => added.Contains(item.Name) && PastePlace.ComesInFront(latest, names[item.Name])).Reverse().ToList())
					latest = Accepted(await client.SetZOrderAsync(remoteDocumentVersion, names[item.Name], true, System.Threading.CancellationToken.None));
				string NewName(string copy) => added.Contains(copy) ? names[copy] : null;
				var data = copied.Items.Where(item => added.Contains(item.Name))
					.SelectMany(item => item.Properties, (item, property) => (Item: item, Property: property, Order: CopiedComponents.DataOrder(property.Name)));
				foreach (var (item, property, _) in data.Where(one => one.Order != null).OrderBy(one => one.Order).ThenBy(one => one.Item.Type != "System.Windows.Forms.BindingSource"))
					await SetAsync(names[item.Name], property.Name, CopiedComponents.Renamed(property, source => NewName(source) ?? source));
				return await WriteCopiedCodeAsync(client, latest, copied, NewName, refused);

				async System.Threading.Tasks.Task SetAsync(string name, string propertyName, string value)
				{
					// A ToolTip on another form gives its property to that form's controls only, and a form without the binding source has no row for it.
					var now = latest.Components.First(component => component.Name == name).Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
					if (now == null || now.Value == value) return;
					try {
						latest = Accepted(await client.SetPropertyAsync(remoteDocumentVersion, name, propertyName, value, System.Threading.CancellationToken.None));
					} catch (Exception exception) when (exception is not OperationCanceledException && client.IsAlive) {
						AddInLog.Log.Warn("Forms designer: " + name + "." + propertyName + " was not pasted: " + exception.Message);
					}
				}
			});
			if (IsRemoteDesignerLoaded) remoteControl.SelectComponents(pasted.ToArray());
			if (refused.Count > 0)
				SD.MessageService.ShowWarning(DesignerText.Get("Designer.Paste.Refused", "This form cannot take:") + " " + String.Join(", ", refused));

			static DesignerSessionState Accepted(DesignerSessionState state)
				=> state.Accepted ? state : throw new FormsDesignerLoadException(state.Error);
		}

		/// <summary>Part of a paste: what only the code says of the copied bindings, the project's settings, the values in the .resx, the items of
		/// collections and the components that others refer to. The
		/// host has no edit for that, so it gets the documents with the changes. The flush that follows returns them, as a part of the same undo step.</summary>
		async System.Threading.Tasks.Task<DesignerSessionState> WriteCopiedCodeAsync(FormsDesignerHostClient client, DesignerSessionState latest, CopiedComponents copied,
			Func<string, string> newName, List<string> refused)
		{
			var edits = await client.FlushAsync(remoteDocumentVersion, System.Threading.CancellationToken.None);
			var designerFile = edits.Files.First(file => hostFiles.Find(file.FileName) == DesignerCodeFile);
			var settings = ProjectSettings();
			var code = copied.WriteBindings(designerFile.Text, IsVisualBasicForm, newName, (name, setting) => {
				var type = latest.Components.First(component => component.Name == name).Properties.FirstOrDefault(property => property.Name == setting.Name)?.TypeName;
				return settings.FirstOrDefault(item => item.Name == setting.Value && item.TypeName == type);
			});
			if (code == designerFile.Text && !copied.HasCode) return latest;
			var snapshot = CreateRemoteSnapshot(remoteDocumentVersion + 1);
			foreach (var file in snapshot.Files)
				if (edits.Files.FirstOrDefault(edit => edit.Kind == file.Kind && hostFiles.Find(edit.FileName) == hostFiles.Find(file.FileName)) is { } edit)
					(file.Text, file.Base64) = (edit.Text, edit.Base64);
			// A new component's values are for every language, so they go into the first file.
			var resource = snapshot.Files.FirstOrDefault(file => file.Kind == "Resource");
			var resx = resource == null ? null : Convert.FromBase64String(resource.Base64);
			var changed = resx;
			code = copied.WriteResources(code, IsVisualBasicForm, newName, ref changed, ProjectResourceTest(), refused);
			code = copied.WriteCode(code, IsVisualBasicForm, DesignerCodeFile.FileName.ToString(), newName, latest.Components.Select(component => component.Name).ToHashSet(StringComparer.Ordinal), UsedRemoteNames(latest), refused);
			if (code == designerFile.Text && ReferenceEquals(changed, resx)) return latest;
			snapshot.Files.First(file => file.Kind == "Designer").Text = code;
			if (!ReferenceEquals(changed, resx)) resource.Base64 = Convert.ToBase64String(changed);
			// The code may name resources of the project that it did not name before.
			snapshot.Files.RemoveAll(file => file.Kind == "ProjectResource");
			AddProjectResourceValues(snapshot, GetProjectForFile());
			FormsProjectToolbox.AddProjectControls(snapshot);
			try {
				var state = await client.UpdateAsync(snapshot, System.Threading.CancellationToken.None);
				if (!state.Accepted) throw new FormsDesignerLoadException(state.Error);
				remoteDocumentVersion = snapshot.Version;
				return state;
			} catch when (ReferenceEquals(remoteClient, client) && client.IsAlive) {
				// The host has the pasted components and the source has not.
				lastLoadedDocuments = null;
				LoadRemoteDesigner(force: true);
				throw;
			}
		}

		/// <summary>The strip that a menu item or a toolbar button goes to, below <paramref name="parent"/>; null for any other component.</summary>
		static string StripOf(DesignerSessionState state, CopiedComponent item, string parent)
		{
			if (item.IsControl || String.IsNullOrEmpty(item.Parent)) return null;
			var owner = state.Components.FirstOrDefault(component => component.Name == parent);
			while (owner is { IsControl: false })
				owner = state.Components.FirstOrDefault(component => component.Name == owner.Parent);
			return owner?.Name;
		}

		public void Delete() => commands.Execute("Delete");

		DesignerComponentInfo SelectedRemoteComponent()
		{
			var selectedName = remoteControl?.SelectedComponentName;
			return String.IsNullOrEmpty(selectedName) ? null
				: RemoteDesignerState?.Components?.FirstOrDefault(component => component.Name == selectedName);
		}

		/// <summary>The selected components a clipboard or delete operation may act on - the same
		/// rule <see cref="SelectionIsRemovable"/> reports, applied to the whole selection. Sharing
		/// the predicate is the point: when these two disagreed, Delete passed its enabled check and
		/// then silently did nothing.</summary>
		List<DesignerComponentInfo> SelectedRemoteComponents() => remoteControl?.SelectedComponentNames
			.Select(name => RemoteDesignerState.Components.FirstOrDefault(component => component.Name == name))
			.Where(component => component != null && !FormsDropContainer.IsPanelOfAnother(component.Name)
				&& DesignerContextMenuPolicy.IsRemovable(component.IsTrayComponent, component.Parent)).ToList()
			?? new List<DesignerComponentInfo>();

		void SelectFormWithoutSelection()
		{
			if (IsRemoteDesignerLoaded && String.IsNullOrEmpty(remoteControl.SelectedComponentName))
				remoteControl.SelectComponent(FormsSelection.Form(RemoteDesignerState?.Components)?.Name);
		}

		async System.Threading.Tasks.Task DeleteRemoteComponentsAsync(List<DesignerComponentInfo> components)
		{
			var selectedNames = new HashSet<string>(components.Select(item => item.Name), StringComparer.Ordinal);
			var roots = components.Where(item => !selectedNames.Contains(item.Parent)).Select(item => item.Name).ToArray();
			if (roots.Length == 0) return;
			try {
				await RunRemoteEditAsync(() => {
					EnsureRemoteDesignerLoaded();
					// The edit before this one may have deleted them already (Delete pressed twice).
					var present = roots.Where(name => RemoteDesignerState.Components.Any(item => item.Name == name)).ToArray();
					return present.Length == 0 ? System.Threading.Tasks.Task.FromResult(RemoteDesignerState)
						: ApplyRemoteEditAsync(() => remoteClient.DeleteElementsAsync(remoteDocumentVersion, present, System.Threading.CancellationToken.None));
				});
				// Without a selection the Properties pad would be empty. Not the container of what was deleted: pressing Delete once more
				// would take it away with all that is in it, and the form cannot be deleted.
				SelectFormWithoutSelection();
			} catch (StreamJsonRpc.RemoteInvocationException exception) when (!DesignerHostRpcErrors.IsStaleVersion(exception)) {
				// The host refuses it, as for a control of the base form, and says why. That is no fault of the designer.
				AddInLog.Log.Warn("WinForms designer refused to delete: " + exception.Message);
				statusNote.Show(exception.Message);
			}
		}

		public void SelectAll()
		{
			if (IsRemoteDesignerLoaded) {
				remoteControl.SelectAllComponents();
			}
		}
		#endregion

		#region Tab Order Handling
		bool tabOrderMode = false;

		/// <summary>Raised on the main thread when a designer view shows or hides its tab order.</summary>
		internal static event Action TabOrderModeChanged;
		public virtual bool IsTabOrderMode {
			get {
				return tabOrderMode;
			}
		}

		public virtual void ShowTabOrder()
		{
			if (!IsTabOrderMode && IsRemoteDesignerLoaded) {
				remoteControl.SetTabOrderMode(true);
				tabOrderMode = true;
				TabOrderModeChanged?.Invoke();
			}
		}

		public virtual void HideTabOrder()
		{
			if (IsTabOrderMode && remoteControl != null) {
				remoteControl.SetTabOrderMode(false);
				tabOrderMode = false;
				TabOrderModeChanged?.Invoke();
			}
		}
		#endregion

		protected void MergeAndUnloadDesigner()
		{
			propertyContainer.Clear();
			if (!this.HasLoadError) {
				MergeFormChanges();
			}
			UnloadRemoteDesigner();
		}

		protected void ReloadDesignerFromMemory()
		{
			using(MemoryStream ms = new MemoryStream(this.sourceCodeStorage.GetFileEncoding(this.DesignerCodeFile).GetBytes(this.DesignerCodeFileContent), false)) {
				this.Load(this.DesignerCodeFile, ms);
			}
			
			UpdatePropertyPad();
		}

		public virtual object ToolsContent {
			// See SharedToolboxAccess's doc comment - the shared palette's "winforms" scope must
			// be seeded (touching WpfDesign.AddIn's facade via reflection) before the Tools pad
			// mounts this content, or a pure WinForms session's pad would have nothing to show.
			// This mirrors how WinUIXamlDesignerViewContent.ToolsContent constructs its facade
			// eagerly, so the same single ListBox (Base's SharedToolbox) is what the pad mounts
			// regardless of which designer opened the file.
			get {
				// ToolsContent is queried by the WPF workbench dispatcher. Registering here keeps
				// SharedToolbox.Instance (which asserts dispatcher affinity) out of this type's
				// static initializer, because legacy/background consumers may construct a view first.
				CustomToolboxCatalog.EnsureRegistered();
				return SharedToolboxAccess.ShowFor(PrimaryFileName is { } file ? SD.ProjectService.FindProjectContainingFile(file) : null);
			}
		}

		void FileServiceFileRemoving(object sender, FileCancelEventArgs e)
		{
			if (!e.Cancel) {
				this.CheckForDesignerCodeFileDeletion(e);
			}
		}

		void CheckForDesignerCodeFileDeletion(FileCancelEventArgs e)
		{
			OpenedFile file;
			
			if (e.IsDirectory) {
				file = this.Files.SingleOrDefault(
					f => FileUtility.IsBaseDirectory(e.FileName, f.FileName)
				);
			} else {
				file = this.Files.SingleOrDefault(
					f => FileUtility.IsEqualFileName(f.FileName, e.FileName)
				);
			}
			
			if (file == null || file == this.PrimaryFile)
				return;
			
			AddInLog.Log.Info("Forms designer: Handling deletion of open designer code file '" + file.FileName + "'");
			
			if (file == this.sourceCodeStorage.DesignerCodeFile) {
				this.UnloadRemoteDesigner();
				this.sourceCodeStorage.DesignerCodeFile = null;
			}
			
			// When any of our designer code files is deleted,
			// remove the file from the file list so that
			// the primary view is not closed because of this event.
			this.Files.Remove(file);
			this.sourceCodeStorage.RemoveFile(file);
		}
	}
}
