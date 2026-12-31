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

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Widgets;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using ICSharpCode.WpfDesign.AddIn.Options;
using ICSharpCode.WpfDesign.SurfaceHost;
using OpenDevelop.Extensibility;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// IViewContent implementation that hosts the WPF designer.
	///
	/// Out-of-process cutover (doc/technotes/wpf-designer.md): drives a spawned
	/// <see cref="WpfSurfaceHostClient"/>/<see cref="WpfSurfaceDesignerControl"/> instead of a
	/// live in-process <c>DesignSurface</c>, mirroring FormsDesignerViewContent/
	/// WinUIXamlDesignerViewContent's own already-converged shape. The host never touches a
	/// target-defined type or loads a project assembly - all real WPF objects, and all type
	/// resolution, live in the child (matches designer-common.md's "no target-type knowledge in
	/// the host" red line the in-process version could not honor).
	/// </summary>
	public class WpfViewContent : AbstractViewContentHandlingLoadErrors, IToolsHost, IOutlineContentHost, IHasPropertyContainer, ICSharpCode.SharpDevelop.WinForms.IUndoHandler, ICSharpCode.SharpDevelop.Workbench.IPendingEdits
	{
		const string OutputChannelName = "WPF Designer";

		public WpfViewContent(OpenedFile file) : base(file)
		{
			// Also while an edit is under way: the step waits for it, and then there is something to undo.
			commands.RegisterStandard(() => client != null && surfaceControl != null && (undoStack.Count > 0 || surfaceControl.HasPendingEdits), () => StartUndoRedo(undo: true),
				() => client != null && surfaceControl != null && (redoStack.Count > 0 || surfaceControl.HasPendingEdits), () => StartUndoRedo(undo: false));
			this.TabPageText = "${res:FormsDesigner.DesignTabPages.DesignTabPage}";
			Application.Current.DispatcherUnhandledException += OnDispatcherUnhandledException;
			projectReloaded = MessageBus<ProjectReloadedMessageEventArgs>.Subscribe(OnProjectChanged);
			SD.BuildService.BuildFinished += OnProjectChanged;
			SD.BuildService.BuildFinished += OnBuildFinished;
			SharedToolbox.Instance.ItemInvoked += OnToolboxItemInvoked;
			typedSource = new TypedSource(ShowTypedSourceAsync);
			savedText = new SavedText(file, this);
		}

		readonly TypedSource typedSource;
		readonly SavedText savedText;
		// The selection is shown again, but the caret belongs to the user who types in the source.
		bool showsTypedSource;
		// The errors of the text that the design shows, see TypedSource.WhyNotShown.
		int shownErrors;
		readonly IDisposable projectReloaded;
		// What the project said at the last load.
		XamlRuntimeKind shownRuntime;
		bool shownManagedRenderer;
		// The OpenAvalon version of the project when it is too new to be designed.
		string? shownNewerVersion;
		// The files of the project and its references that the design host was last given.
		string shownBuild = "";
		WpfSurfaceHostClient? client;
		WpfSurfaceHostBackend backend;
		WpfSurfaceDesignerControl? surfaceControl;
		long documentVersion;
		bool hasLoadedOnce;
		bool wasChangedInDesigner;
		// The text that was loaded last, with the encoding of the file.
		EncodedText? loaded;
		// Guards a superseded async load from applying stale state, and lets LoadInternal skip
		// the acquire/open/update round-trip entirely when nothing changed since the last
		// successful load - see doc/technotes/designer-common.md's Design-tab-activation
		// convention (same pattern as FormsDesignerViewContent.LoadRemoteDesigner).
		long loadGeneration;
		string? lastLoadedSourceText;
		// The text the current (latest-generation) load was started with, until it finishes either way.
		// A Load with the same text while it is still running is the same request again - in the
		// side-by-side workbench that is simply focus moving between the panes - and must wait for it
		// rather than restart it.
		string? inFlightSourceText;
		// Whether the host has been given that text: from then on an edit applies to it (see
		// WpfSurfaceDesignerControl.RequireVersion), before that it would apply to the replaced document.
		bool inFlightTextSent;

		// Undo/redo: whole-document XAML text snapshot stacks, mirroring
		// DesignerViewContent's own remoteUndo/remoteRedo pattern for the WinForms designer -
		// neither backend does real live-element-tree transactional undo (no such RPC exists on
		// either child host); both instead snapshot/restore the WHOLE flushed document text
		// through the existing session/update RPC (client.UpdateAsync), which is already used for
		// every document reload. lastKnownGoodXaml is the text as of the last accepted mutation
		// (or load); OnDocumentChanged pushes it onto undoStack right before replacing it with the
		// new post-mutation text, so Undo can restore exactly what preceded that mutation.
		// An entry is the XAML text to restore plus, when that mutation also changed the code (a new event
		// handler, a renamed element), the means to take that back and do it again, so one Undo or Redo
		// covers both.
		// Edited is the state the mutation led to, which identifies the entry. Selection holds the ids that were selected
		// with that XAML, when the mutation added, removed or moved elements.
		sealed record UndoEntry(string Xaml, CodeCompanion? Companion = null, DesignerSessionState? Edited = null, IReadOnlyList<string>? Selection = null);

		/// <summary>The change of the code that goes with an edit of the XAML.</summary>
		sealed record CodeCompanion(Action Undo, Action Redo);

		readonly Stack<UndoEntry> undoStack = new();
			readonly Stack<UndoEntry> redoStack = new();
			readonly DesignerCommandController commands = new();
		string? lastKnownGoodXaml;
		// Why lastKnownGoodXaml lacks the last edit, or null when it is the current text.
		string? missingTextError;
		// The last design that was complete: the source it was loaded from, or what the designer made of it, its XAML and its errors.
		(string Source, string Xaml, int Errors)? completeDesign;
		// Why completeDesign is shown and not lastLoadedSourceText, or null. The design is not that of the file then, so nobody edits it.
		string? sourceError;
		// Why the text that is typed in the source, and not loaded yet, is not shown, or null.
		string? typedError;
		// The load that the running edit belongs to.
		long editGeneration;
		string? sourceLocationCacheText;
		readonly Dictionary<string, (int Line, int Column)?> sourceLocationCache = new();

			public bool CanUndo => commands.CanExecute("Undo");
			public bool CanRedo => commands.CanExecute("Redo");
		// For Undo and Redo of the Edit menu and the toolbar.
		public bool EnableUndo => CanUndo;
		public bool EnableRedo => CanRedo;

		/// <summary>The current out-of-process surface, or null before the first successful load.
		/// Exposed for DevFlow probes (<c>WpfDesignDevFlowActions</c>) - real UI code should go
		/// through this rather than reaching into <see cref="client"/> directly.</summary>
		public WpfSurfaceDesignerControl? SurfaceControl => surfaceControl;
		public string BackendName => surfaceControl?.BackendName ?? WpfSurfaceHostClient.GetBackendName(backend);
		/// <summary>Diagnostics for the shared child lease, exposed to the designer status surface
		/// so recovery can be observed without giving a test any RPC that the production child
		/// understands.</summary>
		public int HostProcessId => client?.ProcessId ?? 0;
		public int HostRecoveryCount => client?.RecoveryCount ?? 0;
		public bool IsHostAlive => client?.IsAlive == true;

	/// <summary>Terminates the current shared child through the normal process-client lifecycle.
	/// This is deliberately an IDE-side diagnostic operation: it does not add a test command to
	/// the production DDP protocol, and production recovery follows the identical exit path.</summary>
	public bool TerminateDesignHost()
	{
		if (client == null)
			return false;
		client.TerminateHost();
		return true;
	}

		/// <summary>Surface geometry for the resize-drag smoke test: the rendered design bitmap
		/// bounds (frame), the selected element's rendered bounds (element) and its selection
		/// outline (selection) in screen coordinates, plus the bottom-right resize handle. The
		/// selection outline hugs the element exactly (the tree-bounds/rendered-pixel
		/// coordinate mismatch is fixed - see wpf-designer.md), and all three are the shared
		/// <see cref="DesignerSurfaceGeometry"/> shape every designer reports.
		/// </summary>
		public DesignerSurfaceGeometry SurfaceGeometry()
			=> surfaceControl?.SurfaceGeometry() ?? default;

		/// <summary>The screen centers of the gradient handles the canvas shows over the selection.</summary>
		public System.Collections.Generic.IReadOnlyList<(string Name, System.Windows.Point Screen)> BrushHandleScreenPoints()
			=> surfaceControl?.BrushHandleScreenPoints() ?? System.Array.Empty<(string, System.Windows.Point)>();

		/// <summary>Whether the first load has finished and its design is this view's content.</summary>
		internal bool IsDesignShown => hasLoadedOnce && surfaceControl != null && UserContent == surfaceControl;

		/// <summary>The keys and the menu commands, such as Copy, go to the design without a click on it. A box in it that already has the keyboard keeps it.</summary>
		public override object? InitiallyFocusedControl => IsDesignShown && !surfaceControl!.IsKeyboardFocusWithin ? surfaceControl : null;

		protected override void LoadInternal(OpenedFile file, Stream stream)
		{
			Debug.Assert(file == this.PrimaryFile);
			SD.AnalyticsMonitor.TrackFeature(typeof(WpfViewContent), "Load");

			loaded = EncodedText.Read(stream, FileEncoding);
			stream.Position = 0;
			var sourceText = loaded.Text;
			savedText.Exchanged(sourceText);

			var framework = XamlFrameworkDetector.Detect(PrimaryFile.FileName.ToString());
			// The session belongs to the design host of the runtime that the project had.
			var managedRenderer = UsesManagedRenderer(framework.Runtime);
			var newerVersion = NewerVersion(framework.Runtime);
			if (framework.Runtime != XamlRuntimeKind.Unknown && (framework.Runtime != shownRuntime || managedRenderer != shownManagedRenderer || newerVersion != shownNewerVersion)) {
				EndSession();
				shownRuntime = framework.Runtime;
				shownManagedRenderer = managedRenderer;
				shownNewerVersion = newerVersion;
			}

			if (surfaceControl != null && hasLoadedOnce
				// The text the designer itself last produced (what Save wrote) is not an outside
				// change either: the session already is that document. Reloading it threw away
				// the undo history, so leaving for the code-behind after a double-click and
				// coming back lost the very edit the user wanted to undo. After an edit the text
				// first loaded is an outside change, though: the session no longer is that document.
				&& String.Equals(sourceText, wasChangedInDesigner ? lastKnownGoodXaml : lastLoadedSourceText, StringComparison.Ordinal))
			{
				// Nothing changed since the last successful load (e.g. Source -> Design -> Source
				// without editing) - reuse the live session instead of paying another RPC
				// round-trip. See doc/technotes/designer-common.md's Design-tab-activation
				// convention.
				this.UserContent = surfaceControl;
				return;
			}
			if (inFlightSourceText != null && String.Equals(sourceText, inFlightSourceText, StringComparison.Ordinal))
				return;

			var keepsPlaces = false;
			if (hasLoadedOnce && sourceError == null && missingTextError == null && lastKnownGoodXaml != null
				&& (wasChangedInDesigner ? lastKnownGoodXaml : lastLoadedSourceText) is { } shownSource) {
				completeDesign = (shownSource, lastKnownGoodXaml, shownErrors);
				keepsPlaces = DesignerElementTracker.KeepsPlaces(shownSource, sourceText);
			}
			ForgetSourceError();
			wasChangedInDesigner = false;
			undoStack.Clear();
			redoStack.Clear();
			lastKnownGoodXaml = null;
			missingTextError = null;
			// From here on the session no longer counts as the design of that text: if this load fails, the text may come back
			// to what it was, and has to be loaded again.
			lastLoadedSourceText = null;

			var myGeneration = ++loadGeneration;
			inFlightSourceText = null;
			// Keep showing the last-rendered surface (dimmed by the loading overlay) across a
			// reload when one already exists; only fall back to a bare placeholder on this view's
			// very first load.
			DesignerCanvas canvas = (DesignerCanvas?)surfaceControl ?? new DesignerCanvas();
			this.UserContent = canvas;
			// Microsoft WPF and LibreWPF are fully isolated: the project file alone picks the host
			// (XamlFrameworkDetector), on every OS. A Microsoft WPF project is never designed by
			// LibreWPF because Microsoft WPF cannot run here, and a project whose runtime cannot be
			// determined is not guessed at - either way no design host is started.
			if (framework.Runtime == XamlRuntimeKind.Unknown) {
				canvas.BackendName = "WPF";
				canvas.ShowUnavailable(string.Format(ResourceService.GetString("WpfDesign.Status.NeedsProject"), framework.Evidence));
				return;
			}
			backend = WpfSurfaceHostClient.ResolveBackend(framework.Runtime == XamlRuntimeKind.MicrosoftWpf);
			// Name the backend on the toolbar before the host starts, so it is shown whether the
			// host then loads, fails, or cannot run on this OS at all.
			canvas.BackendName = WpfSurfaceHostClient.GetBackendName(backend);
			if (!XamlFrameworkDetector.IsRuntimeSupportedOnThisOS(framework.Runtime)) {
				canvas.ShowUnavailable(DesignerCanvas.UnsupportedOnThisOSMessage("Microsoft WPF", "OpenAvalon"));
				return;
			}
			if (newerVersion != null) {
				canvas.ShowUnavailable(OpenAvalonVersion.UpdateMessage(newerVersion));
				return;
			}
			canvas.SetLoading(true, string.Format(ResourceService.GetString("WpfDesign.Status.StartingHost"), WpfSurfaceHostClient.GetBackendName(backend)));

			inFlightSourceText = sourceText;
			inFlightTextSent = false;
			_ = LoadDesignerAsync(myGeneration, sourceText, backend, keepsPlaces);
		}

		System.Text.Encoding FileEncoding => loaded?.Encoding ?? SD.FileService.DefaultFileEncoding;

		// Later, when the other listeners know the new project, too.
		void OnProjectChanged(object? sender, EventArgs e) => SD.MainThread.InvokeAsyncAndForget(ReloadForOtherRuntime);

		/// <summary>Loads the design again, with the unsaved text, when the project uses another WPF than at the last load.</summary>
		void ReloadForOtherRuntime()
		{
			// Not loaded yet: the first load asks the project.
			if (IsDisposed || loaded == null)
				return;
			var runtime = XamlFrameworkDetector.Detect(PrimaryFile.FileName.ToString()).Runtime;
			if (runtime == shownRuntime && UsesManagedRenderer(runtime) == shownManagedRenderer && NewerVersion(runtime) == shownNewerVersion || runtime is not (XamlRuntimeKind.MicrosoftWpf or XamlRuntimeKind.LibreWpf))
				return;
			LoadAgain();
		}

		/// <summary>Loads the present text, saved or not.</summary>
		void LoadAgain()
		{
			try {
				using var text = new MemoryStream();
				if (PrimaryFile.CurrentView == this) {
					Save(PrimaryFile, text);
				} else if ((PrimaryFile.CurrentView?.GetService(typeof(IFileDocumentProvider)) as IFileDocumentProvider)?.GetDocumentForFile(PrimaryFile) is { } document) {
					new EncodedText(document.Text, FileEncoding).Write(text);
				} else {
					using var stored = PrimaryFile.OpenRead();
					stored.CopyTo(text);
				}
				text.Position = 0;
				Load(PrimaryFile, text);
			} catch (Exception exception) {
				// The design stays as it is, with the edits that it has.
				AddInLog.Log.Error("WPF designer: loading the design again failed", exception);
			}
		}

		/// <summary>Whether the running program draws with OpenAvalon's managed renderer on Windows; the design host then does, too.</summary>
		bool UsesManagedRenderer(XamlRuntimeKind runtime)
			=> runtime == XamlRuntimeKind.LibreWpf && OperatingSystem.IsWindows() && WpfSurfaceHostClient.UsesManagedRenderer(
				(SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName) as MSBuildBasedProject)?.GetEvaluatedProperty("OpenAvalonWindowsManagedRenderer"));

		string? NewerVersion(XamlRuntimeKind runtime) => runtime == XamlRuntimeKind.LibreWpf
			&& SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName) is MSBuildBasedProject project ? OpenAvalonVersion.NewerThanTheIde(project.GetEvaluatedProperty) : null;

		/// <summary>Leaves the design host and the surface that shows its document.</summary>
		void EndSession()
		{
			inFlightSourceText = null;
			if (surfaceControl == null)
				return;
			CloseSession();
			surfaceControl = null;
			hasLoadedOnce = false;
			lastLoadedSourceText = null;
			completeDesign = null;
			sourceError = null;
			typedError = null;
			propertyContainer.SelectedObject = null;
			outline.SetRoot(null!);
			UpdateTasks(new List<DesignerDiagnostic>());
		}

		void CloseSession()
		{
			SD.ProjectService.ProjectItemAdded -= OnReferenceAdded;
			if (surfaceControl != null)
			{
				surfaceControl.SelectionChanged -= OnSelectionChanged;
				surfaceControl.RenameRequestedByUser -= OnRenameRequested;
				surfaceControl.UndoRedoRequested -= OnUndoRedoRequested;
				surfaceControl.Close();
			}
			if (client != null)
				client.Recovered -= OnHostRecovered;
			client?.Dispose();
			client = null;
		}

		/// <summary>
		/// The design host resolves the project's design-time themes (the embedded
		/// <c>Themes/*.xaml</c> convention) and any custom control types from the project's
		/// compiled assembly, so that assembly has to exist - and be current - before the first
		/// frame is composed; otherwise the child reports "project assembly unavailable" and the
		/// design falls back to unresolved DynamicResource brushes. Build the containing project
		/// when the shared coordinator observes that the active MSBuild target graph is stale. A
		/// source-only XAML update deliberately does not cause a build. A failed unchanged input
		/// fingerprint is not retried on every Design-tab activation.
		/// </summary>
		async System.Threading.Tasks.Task BuildProjectForDesignerAsync()
		{
			var project = SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName);
			if (project == null || project.FileName == null || !File.Exists(project.FileName.ToString()))
				return;

			try {
				var outcome = await DesignerBuildCoordinator.EnsureBuiltAsync(project, report: message => {
					if (UserContent is DesignerCanvas loadingCanvas)
						loadingCanvas.SetLoading(true, message);
					DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName), message);
				});
				AddInLog.Log.Info($"WPF designer: build gate for {project.Name}: started={outcome.BuildStarted}, usable={outcome.IsUsable}, error={outcome.Error}");
				if (!outcome.IsUsable)
					DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName), "Designer build unavailable: " + outcome.Error);
			} catch (Exception exception) {
				AddInLog.Log.Warn("WPF designer: building " + project.Name + " failed: " + exception.Message);
				DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName),
					"Building " + project.Name + " failed: " + exception.Message);
			}
		}

		static readonly bool traceTimes = Environment.GetEnvironmentVariable("OPENDEVELOP_DESIGNER_TRACE") == "1";

		/// <summary>The IDE's part of the times that the host writes with the same clock, see its StartTrace.</summary>
		static readonly WpfHostOutput hostOutput = new WpfHostOutput();
		// Whoever traces, and the integration tests, read the whole story of the host in the pad.
		static readonly bool showAllHostLines = traceTimes || Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1";

		static void ShowHostLine(string line)
		{
			if (showAllHostLines || hostOutput.IsForUser(line))
				DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName), line);
			else
				AddInLog.Log.Info(line);
		}

		static void Trace(string message)
		{
			if (traceTimes)
				DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName), $"IDE: {Environment.TickCount64} ms: {message}");
		}

		/// <summary>
		/// Acquires the shared surface host (first load only) and opens/updates the document,
		/// never blocking the dispatcher. Every <c>await</c> here resumes back on the dispatcher
		/// (LoadInternal, which started this chain, runs on it, and no ConfigureAwait(false) is
		/// used), so the UI-touching code after each await is safe to run directly - it is guarded
		/// by <paramref name="generation"/> in case a newer load (or Dispose) superseded this one
		/// while the round-trip was in flight.
		/// </summary>
		/// <param name="keepsPlaces">The elements have the ids that they have in the design shown now: an edit that waits for this
		/// load finds an element without a name again.</param>
		async System.Threading.Tasks.Task LoadDesignerAsync(long generation, string sourceText, WpfSurfaceHostBackend selectedBackend, bool keepsPlaces)
		{
			try
			{
				// One shared child may serve many documents. Route at connection creation (in the
				// Remote client), not per document, so each host line appears once in this channel.
				WpfSurfaceHostClient.OutputLineSink ??= ShowHostLine;
				DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName),
					"Opening " + PrimaryFile.FileName + " with " + WpfSurfaceHostClient.GetBackendName(selectedBackend) + " host.");
				Trace("load begins");
				if (surfaceControl == null)
				{
					await BuildProjectForDesignerAsync();
					Trace("build checked");
					if (generation != loadGeneration || IsDisposed)
						return;
					AddInLog.Log.Info("WPF designer: acquiring shared surface host");
					// No fallback to a different backend: a WPF project must never be designed by
					// the LibreWPF host, and vice versa - fail loudly instead of silently swapping.
					var hostDllPath = WpfSurfaceHostClient.LocateChildDll(selectedBackend)
						?? throw new InvalidOperationException(
							$"Could not locate the {WpfSurfaceHostClient.GetBackendName(selectedBackend)} design host under this assembly's " +
							$"{(selectedBackend == WpfSurfaceHostBackend.MicrosoftWpf ? "MicrosoftHost" : "Host")} subfolder. " +
							"It must be built and deployed there before this backend can be used.");
					var acquiredClient = await WpfSurfaceHostClient.AcquireSharedAsync(hostDllPath, CancellationToken.None, managedRenderer: shownManagedRenderer);
					AddInLog.Log.Info($"WPF designer: acquired surface host pid={acquiredClient.ProcessId}");
					Trace("host ready");
					if (generation != loadGeneration || IsDisposed) { acquiredClient.Dispose(); return; }
					client = acquiredClient;
					client.Recovered += OnHostRecovered;
					surfaceControl = new WpfSurfaceDesignerControl(client, WpfSurfaceHostClient.GetBackendName(selectedBackend));
					surfaceControl.SelectionChanged += OnSelectionChanged;
					surfaceControl.RenameRequestedByUser += OnRenameRequested;
					surfaceControl.DocumentCommitted = OnDocumentCommittedAsync;
					surfaceControl.PrepareEdit = TakeOverFile;
					surfaceControl.ActivateForEdit = ActivateForEdit;
					surfaceControl.CanTypeText = CanTypeText;
					surfaceControl.CreateEventMethod = CreateEventMethod;
					surfaceControl.PrepareCodeRename = PrepareCodeRenameAsync;
					surfaceControl.RenamedInCode += OnRenamedInCode;
					surfaceControl.UndoRedoRequested += OnUndoRedoRequested;
					surfaceControl.ImageSourceCandidates = ProjectImageSources;
					surfaceControl.UsesWindowsForms = ProjectUsesWindowsForms;
					surfaceControl.ResourceNavigation = FindResourceNavigation;
					surfaceControl.EventHandlers = WpfCodeBehindHandlers.FindsMethods(PrimaryFile.FileName) ? FindEventHandlers : null;
					InitWpfToolbox();
					Trace("designer control and toolbox made");
				}

				var control = surfaceControl;
				await control.RunInTurnAsync(async () => {
					if (generation != loadGeneration || IsDisposed)
						return false;
					var snapshot = CreateSnapshot(++documentVersion);
					Trace("snapshot made");
					AddInLog.Log.Info($"WPF designer: opening document version={snapshot.Version}");
					inFlightTextSent = true;
					var state = hasLoadedOnce
						? await control.UpdateAsync(snapshot)
						: await control.OpenAsync(snapshot);
					AddInLog.Log.Info($"WPF designer: document response accepted={state.Accepted}");
					Trace("answer received");

					if (generation != loadGeneration || IsDisposed)
						return false; // a newer load (or Dispose) superseded this one while in flight

					// As while the source is typed: a text with an error leaves the last picture. The design that the host makes of
					// it lacks elements, and an edit of that writes XAML that no longer loads.
					if (completeDesign is { } complete && sourceText != complete.Source && TypedSource.WhyNotShown(state, complete.Errors) is { } reason)
						return await ShowCompleteDesignAsync(control, complete, state.Diagnostics, reason);

					// Baseline for Undo/Redo: the first mutation's OnDocumentChanged pushes THIS text
					// (not the not-yet-fetched post-mutation text) onto undoStack. Taken before Show:
					// the surface is editable as soon as it shows, and an edit made before the baseline
					// existed was not undoable.
					if (state.Accepted)
					{
						AddInLog.Log.Info("WPF designer: flushing initial document baseline");
						var baseline = await FlushCurrentXamlAsync(client!);
						if (generation != loadGeneration || IsDisposed)
							return false;
						lastKnownGoodXaml = baseline;
					}

					// OpenAsync/UpdateAsync deliberately do not render internally (see
					// WpfSurfaceDesignerControl.Show's remarks) - resuming here without
					// ConfigureAwait(false) means this is still the dispatcher thread, so calling
					// Show() directly, synchronously, right here is correct and safe.
					control.Show(state, idsMoved: !keepsPlaces);
					if (!state.Accepted)
						throw new WpfDesignerLoadException(state.Error);
					hasLoadedOnce = true;
					shownErrors = TypedSource.ErrorsOf(state);
					UpdateTasks(state.Diagnostics);
					UpdateOutline(state);
					// A Source/Design focus change can finish this asynchronous load after the user has
					// already reselected an element.  Clearing unconditionally here races that selection
					// and leaves the document-owned Properties pad empty even though the surface still
					// has a valid selected adapter.  Synchronize from the committed surface instead; an
					// initial load naturally produces an empty container because it has no selection.
					OnSelectionChanged(surfaceControl, EventArgs.Empty);
					lastLoadedSourceText = sourceText;
					this.UserContent = surfaceControl;
					AddInLog.Log.Info("WPF designer: initial document baseline ready");
					Trace("page shown");
					if (traceTimes)
						SD.MainThread.InvokeAsyncAndForget(() => Trace("IDE idle"), System.Windows.Threading.DispatcherPriority.ContextIdle);
					// In this turn: an edit that waits for the next one must find the load finished.
					inFlightSourceText = null;
					return true;
				});
			}
			catch (Exception e)
			{
				if (generation == loadGeneration && !IsDisposed)
					ShowDesignerError(e);
			}
			finally
			{
				// Only this attempt's own record: a superseded attempt finishing must not release the
				// newer one that replaced it.
				if (generation == loadGeneration)
				{
					inFlightSourceText = null;
					// Also after a failure: the text can be repaired in the source beside it.
					if (!IsDisposed)
						typedSource.Watch(FindSourceEditor()?.Document);
				}
			}
		}

		/// <summary>Gives the host the last complete design again and shows it, with the errors of the source that was to be loaded.
		/// The file keeps that source, and edits are refused (<see cref="TakeOverFile"/>) until one without the error is loaded.</summary>
		async System.Threading.Tasks.Task<bool> ShowCompleteDesignAsync(WpfSurfaceDesignerControl control, (string Source, string Xaml, int Errors) complete,
			List<DesignerDiagnostic> errors, string reason)
		{
			var generation = loadGeneration;
			var snapshot = CreateSnapshot(++documentVersion);
			SetPrimaryText(snapshot, complete.Xaml);
			var state = await control.UpdateAsync(snapshot);
			if (generation != loadGeneration || IsDisposed)
				return false;
			if (!state.Accepted)
				throw new WpfDesignerLoadException(reason);
			sourceError = reason;
			lastKnownGoodXaml = complete.Xaml;
			lastLoadedSourceText = loaded!.Text;
			shownErrors = complete.Errors;
			control.Show(state, idsMoved: true);
			control.ShowSourceIsUnfinished(reason);
			UpdateTasks(errors);
			UpdateOutline(state);
			OnSelectionChanged(control, EventArgs.Empty);
			UserContent = control;
			inFlightSourceText = null;
			return true;
		}

		static string SourceErrorText(string reason) => string.Format(ResourceService.GetString("WpfDesign.Status.SourceUnfinished"), reason);

		void ForgetSourceError()
		{
			ForgetInStatusBar(sourceError);
			sourceError = null;
			ForgetTypedError();
		}

		void ForgetTypedError()
		{
			ForgetInStatusBar(typedError);
			typedError = null;
		}

		/// <summary>A refused edit has left the error in the status bar.</summary>
		static void ForgetInStatusBar(string? reason)
		{
			if (reason != null && SD.StatusBar.CurrentMessage == SourceErrorText(reason))
				SD.StatusBar.SetMessage("");
		}

		/// <summary>Whether a box for text may open on the surface. With an error in the source, loaded or just typed, the text would
		/// be refused after the user has written it.</summary>
		bool CanTypeText()
		{
			if ((IsSourceTyped() ? typedError ?? sourceError : sourceError) is not { } reason)
				return true;
			SD.StatusBar.SetMessage(SourceErrorText(reason));
			return false;
		}

		/// <summary>In a split document, shows the design of the text that is being typed in the source. The source stays the active
		/// view. Text that is not finished leaves the design as it is. Returns false when it has to be tried again later.</summary>
		async System.Threading.Tasks.Task<bool> ShowTypedSourceAsync()
		{
			if (!IsSourceTyped() || surfaceControl is not { } control || client == null)
				return true;
			// A design that is not on the screen loads the text when it is activated.
			if ((Control as UIElement)?.IsVisible != true)
				return true;
			if (inFlightSourceText != null || client.IsRecovering || control.IsMouseCaptureWithin)
				return false;
			return await control.RunInTurnAsync(async () => {
				if (IsDisposed || control != surfaceControl || !IsSourceTyped() || FindSourceEditor()?.Document.Text is not { } text)
					return true;
				if (inFlightSourceText != null)
					return false;
				if (string.Equals(text, wasChangedInDesigner ? lastKnownGoodXaml : lastLoadedSourceText, StringComparison.Ordinal)) {
					// Back to what the design shows, or to the text it could not show.
					ForgetTypedError();
					if (sourceError != null)
						control.ShowSourceIsUnfinished(sourceError);
					else if (UserContent == control)
						control.ShowFrameStatus();
					return true;
				}
				if (TypedSource.WhyNotXml(text) is { } reason) {
					ForgetTypedError();
					typedError = reason;
					control.ShowSourceIsUnfinished(reason);
					return true;
				}
				var generation = loadGeneration;
				var snapshot = CreateSnapshot(++documentVersion);
				SetPrimaryText(snapshot, text);
				var state = hasLoadedOnce ? await control.UpdateAsync(snapshot) : await control.OpenAsync(snapshot);
				if (generation != loadGeneration || IsDisposed)
					return true;
				var unfinished = TypedSource.WhyNotShown(state, lastLoadedSourceText == null ? int.MaxValue : shownErrors);
				// The design has become the active view meanwhile, and its text is the one it showed before: otherwise a load would have begun.
				if (unfinished != null || !IsSourceTyped()) {
					// The host has no document now, or that of the unfinished text.
					if (lastLoadedSourceText == null || missingTextError != null || lastKnownGoodXaml == null)
						return true;
					snapshot = CreateSnapshot(++documentVersion);
					SetPrimaryText(snapshot, lastKnownGoodXaml);
					state = await control.UpdateAsync(snapshot);
					if (generation != loadGeneration || IsDisposed)
						return true;
					control.Show(state);
					if (unfinished != null) {
						ForgetTypedError();
						typedError = unfinished;
						control.ShowSourceIsUnfinished(unfinished);
					}
					return true;
				}
				var baseline = await FlushCurrentXamlAsync(client!);
				if (generation != loadGeneration || IsDisposed)
					return true;
				// From here on this is the text that was loaded last, as after a change to the design and back.
				loaded = new EncodedText(text, FileEncoding);
				lastLoadedSourceText = text;
				lastKnownGoodXaml = baseline;
				missingTextError = null;
				ForgetSourceError();
				wasChangedInDesigner = false;
				undoStack.Clear();
				redoStack.Clear();
				hasLoadedOnce = true;
				shownErrors = TypedSource.ErrorsOf(state);
				showsTypedSource = true;
				try {
					control.Show(state, idsMoved: true);
					UpdateTasks(state.Diagnostics, showPad: false);
					UpdateOutline(state);
					OnSelectionChanged(control, EventArgs.Empty);
					if (UserContent != control)
						UserContent = control;
				} finally {
					showsTypedSource = false;
				}
				CommandManager.InvalidateRequerySuggested();
				return true;
			});
		}

		/// <summary>Whether another view, the source, has the text that counts.</summary>
		bool IsSourceTyped() => !IsDisposed && PrimaryFile.CurrentView is { } active && active != this;

		static void SetPrimaryText(DesignerDocumentSnapshot snapshot, string text)
			=> snapshot.Files.First(file => file.FileName == snapshot.PrimaryFileName).Text = text;

		/// <summary>The project's image files (any build action), relative to this XAML file, for
		/// the Properties pad's image-source picker; read when a row is shown, so a newly added
		/// image appears without reopening the document.</summary>
		IReadOnlyList<string> ProjectImageSources()
		{
			var project = SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName);
			return project == null ? Array.Empty<string>()
				: ProjectImagePaths.RelativeTo(PrimaryFile.FileName.ToString(),
					project.Items.OfType<FileProjectItem>().Select(item => item.FileName.ToString()));
		}

		bool ProjectUsesWindowsForms()
		{
			// UseWinForms is OpenAvalon's other name for it. Without a project nothing is known.
			return SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName) is not MSBuildBasedProject project
				|| new[] { "UseWindowsForms", "UseWinForms" }.Any(name => string.Equals(project.GetEvaluatedProperty(name)?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
		}

		static bool UsesImplicitXamlNamespaces(IProject project)
			=> project is MSBuildBasedProject msbuild && XsgProjectFeatures.ImplicitXamlNamespaces(msbuild.GetEvaluatedProperty);

		DesignerDocumentSnapshot CreateSnapshot(long version)
		{
			var project = SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName);
			var snapshot = new DesignerDocumentSnapshot {
				Version = version,
				ProjectFileName = project?.FileName.ToString() ?? "",
				TargetFramework = ProjectTargetFrameworkService.GetActiveTargetFramework(project) ?? "",
				ProjectAssemblyPath = GetManagedAssemblyPath(project),
				PrimaryFileName = PrimaryFile.FileName.ToString(),
				Language = "",
				ImplicitXamlNamespaces = UsesImplicitXamlNamespaces(project),
				CSharpExpressions = project is MSBuildBasedProject expressionProject && XsgProjectFeatures.CSharpExpressions(expressionProject.GetEvaluatedProperty),
				XBind = project is MSBuildBasedProject xBindProject && XsgProjectFeatures.XBind(xBindProject.GetEvaluatedProperty)
			};
			if (snapshot.ImplicitXamlNamespaces)
				snapshot.GlobalUsingNamespaces.AddRange(XsgProjectFeatures.GlobalUsingNamespaces(project));
			// Do not run MSBuild ResolveAssemblyReferences synchronously from LoadInternal. It can
			// block the dispatcher indefinitely while project evaluation/build hosts are busy, which
			// also makes every DevFlow request time out. The built files are available metadata: pass
			// them to the child so referenced custom controls participate in its toolbox/type finder
			// without loading a project assembly in the IDE.
			snapshot.ReferencedAssemblyPaths.AddRange(DesignerReferencePaths.Find(snapshot.ProjectAssemblyPath, snapshot.ProjectFileName, ReferenceOutputs(project)));

			shownBuild = BuildOf(snapshot);

			snapshot.Files.Add(new DesignerSourceFileSnapshot {
				FileName = snapshot.PrimaryFileName, Kind = "Source", Text = loaded!.Text
			});

			if (WpfEditorOptions.EnableAppXamlParsing && project != null)
			{
				var appXamlItem = project.Items.OfType<FileProjectItem>()
					.FirstOrDefault(item => item.FileName.GetFileName().Equals("app.xaml", StringComparison.OrdinalIgnoreCase));
				if (appXamlItem != null)
				{
					try
					{
						var appFile = SD.FileService.GetOrCreateOpenedFile(appXamlItem.FileName);
						using var appStream = appFile.OpenRead();
						using var appReader = new StreamReader(appStream);
						snapshot.Files.Add(new DesignerSourceFileSnapshot {
							FileName = appXamlItem.FileName.ToString(), Kind = "AppXaml", Text = appReader.ReadToEnd()
						});
					}
					catch (Exception ex)
					{
						AddInLog.Log.Warn("WPF designer: could not read app.xaml for resource loading", ex);
					}
				}
			}
			return snapshot;
		}

		/// <summary>Changes when a build writes one of the assemblies that the design uses.</summary>
		static string BuildOf(DesignerDocumentSnapshot snapshot)
			=> string.Join('\n', snapshot.ReferencedAssemblyPaths.Append(snapshot.ProjectAssemblyPath).Where(File.Exists)
				.Select(path => new FileInfo(path)).Select(file => file.FullName + "|" + file.LastWriteTimeUtc.Ticks + "|" + file.Length));

		/// <summary>The files of the project's references, where the project itself says which they are.</summary>
		static IEnumerable<string> ReferenceOutputs(IProject? project)
			=> project == null ? [] : project.Items.OfType<ReferenceProjectItem>().Select(item => item is ProjectReferenceProjectItem reference
				? reference.ReferenceOutputAssembly ? GetManagedAssemblyPath(reference.ReferencedProject) : ""
				: string.IsNullOrEmpty(item.HintPath) ? "" : Path.GetFullPath(Path.Combine(project.Directory, item.HintPath))).Where(path => path.Length > 0).ToList();

		/// <summary>OutputAssemblyFullPath can point at the apphost (an extensionless executable
		/// on Unix, or a ".exe" native shim on Windows) instead of the managed assembly; the child
		/// needs the managed ".dll", so prefer the sibling when it exists - same fix
		/// FormsDesignerViewContent.GetManagedAssemblyPath already established.</summary>
		static string GetManagedAssemblyPath(IProject? project)
		{
			var path = project?.OutputAssemblyFullPath.ToString() ?? "";
			if (string.IsNullOrEmpty(path) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				return path;
			var dll = Path.ChangeExtension(path, ".dll");
			return File.Exists(dll) ? dll : path;
		}

		/// <summary>A double click or Enter in the Toolbox, which all documents share. The source beside the design may be the active half.</summary>
		void OnToolboxItemInvoked(object? sender, SharedToolboxItem item)
		{
			if (!IsInActiveWindow || surfaceControl is not { IsVisible: true } || item.Payload is not DesignerToolboxItemInfo info)
				return;
			SharedToolbox.Instance.ResetSelection();
			surfaceControl.AddItem(info);
		}

		void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
		{
			if (IsDisposed || !IsActiveViewContent || surfaceControl == null || UserContent != surfaceControl || !IsFromDesigner(e.Exception))
				return;

			AddInLog.Log.Error("Unhandled WPF designer UI exception", e.Exception);
			e.Handled = true;
			ShowDesignerError(e.Exception);
		}

		/// <summary>Whether code of the designer took part. A fault elsewhere in the IDE is reported by the IDE and leaves the design.</summary>
		internal static bool IsFromDesigner(Exception exception)
			=> exception.ToString() is var text && (text.Contains(" ICSharpCode.WpfDesign.", StringComparison.Ordinal) || text.Contains(" ICSharpCode.SharpDevelop.Designer.", StringComparison.Ordinal));

		void ShowDesignerError(Exception exception)
		{
			outline.SetRoot(null!);
			propertyContainer.SelectedObject = null;
			this.UserContent = new WpfDocumentError(exception);
		}

		protected override void SaveInternal(OpenedFile file, Stream stream)
		{
			// The save commands have waited already. Switching to the source view also comes here.
			if (surfaceControl?.HasPendingEdits == true)
				ICSharpCode.SharpDevelop.Workbench.PendingEdits.Finish(new IViewContent[] { this });
			if (wasChangedInDesigner)
			{
				SD.AnalyticsMonitor.TrackFeature(typeof(WpfViewContent), "Save");
				// Every edit brings this text up to date before it counts as done, so there is nothing to ask the host for.
				var text = missingTextError == null && lastKnownGoodXaml != null ? lastKnownGoodXaml
					: throw new InvalidOperationException("The WPF designer does not have the text of the last change. " + missingTextError);
				new EncodedText(text, FileEncoding).Write(stream);
				savedText.Exchanged(text);
			}
			else
			{
				loaded!.Write(stream);
				savedText.Exchanged(loaded.Text);
			}
		}

		bool ICSharpCode.SharpDevelop.Workbench.IPendingEdits.HasPendingEdits => surfaceControl?.HasPendingEdits == true;

		System.Threading.Tasks.Task ICSharpCode.SharpDevelop.Workbench.IPendingEdits.WhenEditsLandedAsync()
			=> surfaceControl?.WhenEditsLandedAsync() ?? System.Threading.Tasks.Task.CompletedTask;

		public static List<SDTask> DllLoadErrors = new List<SDTask>();
		List<SDTask> tasks = new List<SDTask>();

		void UpdateTasks(List<DesignerDiagnostic> diagnostics, bool showPad = true)
		{
			foreach (var task in tasks)
				TaskService.Remove(task);
			tasks.Clear();

			foreach (var diagnostic in diagnostics)
			{
				FileName fileName = string.IsNullOrWhiteSpace(diagnostic.FileName)
					? PrimaryFile.FileName : FileName.Create(diagnostic.FileName);
				var taskType = string.Equals(diagnostic.Severity, "Warning", StringComparison.OrdinalIgnoreCase)
					? SharpDevelop.TaskType.Warning : SharpDevelop.TaskType.Error;
				// DDP diagnostics, SDTask and FileService all use 1-based columns. Do not adjust this
				// value as though it were an editor offset, or Error List navigation lands one character
				// before the parser's reported token.
				var task = new SDTask(fileName, diagnostic.Message, Math.Max(1, diagnostic.Column), diagnostic.Line, taskType);
				tasks.Add(task);
				TaskService.Add(task);
			}

			TaskService.AddRange(DllLoadErrors);

			if (diagnostics.Count != 0 && showPad)
				SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Gui.ErrorListPad").BringPadToFront();
		}

		void OnSelectionChanged(object? sender, EventArgs e)
		{
			var adapters = surfaceControl?.SelectedPropertyAdapters ?? Array.Empty<object>();
			propertyContainer.SelectedObject = adapters.Length > 1 ? new DesignerMultiPropertyAdapter(adapters) : adapters.FirstOrDefault();
			shellSelection.Select(surfaceControl?.SelectedElementIds ?? Array.Empty<string>());
			// Design surface -> Document Outline: mirror the selection without re-triggering the
			// outline -> surface path. The outline raises SelectionCommitted for a programmatic
			// selection too, so an explicit guard is required to preserve secondary selections.
			syncingOutlineSelection = true;
			try { outline.SelectNodesById(surfaceControl?.SelectedElementIds ?? Array.Empty<string>()); }
			finally { syncingOutlineSelection = false; }
			// The source editor is the other view of this same OpenedFile.  Keep its caret on
			// the selected XAML element without activating it: the side-by-side workbench then
			// shows designer, Outline and source as one selection rather than making a canvas
			// click throw the user out of Design view.
			if (!showsTypedSource)
				NavigateSelectionToSource();
			CommandManager.InvalidateRequerySuggested();
		}

		/// <summary>Maps the selected protocol node back to its XAML start tag and updates the
		/// sibling source editor. The protocol path is a child-index path from the markup root;
		/// a real x:Name is preferred because it remains stable across object-property syntax.</summary>
		public sealed record SourceLocation(string FileName, int Line, int Column, string LineText);

		public SourceLocation? NavigateSelectionToSource()
		{
			var node = surfaceControl?.SelectedNode;
			if (node == null || node.IsTemplatePart || !node.IsDesignable)
				return null;
			var editor = FindSourceEditor();
			if (editor == null)
				return null;
			var sourceText = editor.Document.Text;
			if (!string.Equals(sourceLocationCacheText, sourceText, StringComparison.Ordinal)) {
				sourceLocationCacheText = sourceText;
				sourceLocationCache.Clear();
			}
			var key = node.Path + "\0" + node.Name + "\0" + node.Type;
			if (!sourceLocationCache.TryGetValue(key, out var location)) {
				location = FindSourceLocation(sourceText, node);
				sourceLocationCache.Add(key, location);
			}
			if (location == null)
				return null;
			editor.JumpTo(location.Value.Line, location.Value.Column);
			var line = sourceText.Split('\n')[location.Value.Line - 1].TrimEnd('\r');
			return new SourceLocation(editor.FileName.ToString(), location.Value.Line, location.Value.Column, line);
		}

		ICSharpCode.SharpDevelop.Editor.ITextEditor? FindSourceEditor()
		{
			var window = WorkbenchWindow;
			if (window != null)
				foreach (var content in window.ViewContents)
					if (content != this && content.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextEditor)) is ICSharpCode.SharpDevelop.Editor.ITextEditor editor
						&& FileUtility.IsEqualFileName(editor.FileName, PrimaryFile.FileName))
						return editor;
			return SD.FileService.GetOpenFile(PrimaryFile.FileName)?.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextEditor)) as ICSharpCode.SharpDevelop.Editor.ITextEditor;
		}

		static (int Line, int Column)? FindSourceLocation(string text, DesignerElementNode node)
		{
			try {
				var document = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
				var root = document.Root;
				if (root == null)
					return null;
				// Prefer the protocol path: x:Name is unique only inside a XAML namescope, while
				// the path is document-wide. Object-property syntax can add a path the simple XML
				// walk does not represent, so a named element is the intentional fallback there.
				var element = FindSourceElement(root, node);
				if (element == null)
					return null;
				var info = (IXmlLineInfo)element;
				return info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : null;
			} catch (XmlException) {
				return null;
			}
		}

		static XElement? FindSourceElement(XElement root, DesignerElementNode node)
		{
			XElement? element = FindElementAtPath(root, node.Path);
			if (element == null || !string.Equals(element.Name.LocalName, node.Type, StringComparison.Ordinal)
				|| node.Name != null && !element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == node.Name))
				element = !string.IsNullOrEmpty(node.Name)
					? root.DescendantsAndSelf().FirstOrDefault(candidate => candidate.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == node.Name))
					: null;
			return element != null && string.Equals(element.Name.LocalName, node.Type, StringComparison.Ordinal) ? element : null;
		}

		System.Threading.Tasks.Task<IReadOnlyList<string>> FindEventHandlers(DesignerEventInfo @event)
			=> EventHandlerSignature.KnownEventArgsTypeName(@event.HandlerTypeName) is { } argsType
				? WpfCodeBehindHandlers.FindMethodsAsync(PrimaryFile.FileName, lastKnownGoodXaml, argsType)
				: System.Threading.Tasks.Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

		/// <summary>For a property whose value refers to a resource, as an attribute or as an element: what goes to its definition, as Go To
		/// Definition on that name in the source does, so it finds App.xaml and merged dictionaries too. Null for any other property.</summary>
		Action? FindResourceNavigation(DesignerElementNode node, string propertyName)
		{
			// The source editor behind the designer does not have the last edits yet.
			if (missingTextError != null || lastKnownGoodXaml is not { } text)
				return null;
			try {
				var root = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo).Root;
				if (root == null || FindSourceElement(root, node) is not { } element || ResourceReferenceSource.Find(text, element, propertyName) is not { } reference)
					return null;
				return () => GoToResource(text, reference.Offset + 1, reference.Key, element);
			} catch (XmlException) {
				return null;
			}
		}

		async void GoToResource(string text, int offset, string key, XElement element)
		{
			try {
				if (await ICSharpCode.SharpDevelop.Editor.Commands.GoToDefinition.GoAsync(PrimaryFile.FileName, text, offset))
					return;
				// Just after a project was opened the language server does not know the project's files yet, for many seconds.
				if (ResourceReferenceSource.FindDefinition(element, key) is { } own)
					SD.FileService.PreviewFilePosition(PrimaryFile.FileName, own.Line, own.Column);
				else if (FindSharedResource(key) is { } place)
					SD.FileService.PreviewFilePosition(place.File, place.Line, place.Column);
				else
					SD.MessageService.ShowMessage(string.Format(DesignerText.Get("Designer.GoToDefinition.NotFound", "The definition of the resource {0} was not found."), key));
			} catch (Exception exception) {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		/// <summary>The place of a key that exactly one of the project's shared dictionaries defines: App.xaml and the files whose root is a
		/// ResourceDictionary. The resources of another page are out of reach for this one.</summary>
		(FileName File, int Line, int Column)? FindSharedResource(string key)
		{
			XName keyName = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
			var places = new List<(FileName, int, int)>();
			var files = SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName)?.Items.OfType<FileProjectItem>().Select(item => item.FileName)
				.Where(file => file != PrimaryFile.FileName && file.HasExtension(".xaml")).Distinct() ?? Enumerable.Empty<FileName>();
			foreach (var file in files) {
				try {
					var root = XDocument.Parse(SD.FileService.GetFileContent(file).Text, LoadOptions.SetLineInfo).Root;
					if (root?.Name.LocalName is not ("Application" or "ResourceDictionary"))
						continue;
					places.AddRange(root.Descendants().Select(element => element.Attribute(keyName)).Where(attribute => attribute?.Value == key)
						.Select(attribute => (file, ((IXmlLineInfo)attribute!).LineNumber, ((IXmlLineInfo)attribute).LinePosition)));
				} catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException) {
					AddInLog.Log.Debug("WPF designer: " + file + " was not searched for a resource: " + exception.Message);
				}
			}
			return places.Count == 1 ? places[0] : null;
		}

		static XElement? FindElementAtPath(XElement root, string path)
		{
			var current = root;
			if (string.IsNullOrEmpty(path))
				return current;
			foreach (var segment in path.Split(',')) {
				if (!int.TryParse(segment, out var index))
					return null;
				var children = current.Elements().Where(element => !element.Name.LocalName.Contains('.', StringComparison.Ordinal)).ToArray();
				if (index < 0 || index >= children.Length)
					return null;
				current = children[index];
			}
			return current;
		}

		/// <summary>F2 uses the same <c>design/rename</c> mutation as Properties. Keeping the dialog in the view makes the canvas
		/// reusable by non-WPF backends, which may use a different identity or no rename at all.</summary>
		async void OnRenameRequested(object? sender, EventArgs e)
		{
			if (surfaceControl?.SelectedNode?.Name is not { Length: > 0 } oldName || surfaceControl.TakeSelectedElement() is not { } element)
				return;
			var newName = SD.MessageService.ShowInputBox("${res:SharpDevelop.Refactoring.Rename}", "${res:Designer.Rename.NewName}", oldName)?.Trim();
			if (string.IsNullOrEmpty(newName) || string.Equals(oldName, newName, StringComparison.Ordinal))
				return;
			try
			{
				var changed = await surfaceControl.RenameAsync(element, oldName, newName);
				if (changed == null || !changed.Accepted)
				{
					if (changed != null && !string.IsNullOrWhiteSpace(changed.Error))
						SD.MessageService.ShowError(changed.Error);
					return;
				}
			}
			catch (Exception) when (IsDisposed)
			{
				// Closed before the host answered.
			}
			catch (Exception exception)
			{
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		async System.Threading.Tasks.Task<DesignerCodeRename?> PrepareCodeRenameAsync(string oldName, string newName)
		{
			var codePath = new[] { ".cs", ".vb" }.Select(extension => PrimaryFile.FileName + extension).FirstOrDefault(System.IO.File.Exists);
			// The field belongs to the element of the window; a template can have one of the same name, and the class has no field then.
			if (codePath == null || WpfCodeBehindHandlers.FullClassNameOf(lastKnownGoodXaml) is not { } className
				|| XDocument.Parse(lastKnownGoodXaml!).Descendants().SelectMany(element => element.Attributes())
					.Count(attribute => attribute.Name.LocalName == "Name" && attribute.Value == oldName) != 1)
				return null;
			return await DesignerCodeRename.PrepareAsync(codePath, className, oldName, newName, generated: true);
		}

		void OnRenamedInCode(DesignerCodeRename rename, DesignerSessionState edited)
		{
			rename.Apply();
			AttachToUndo(edited, new CodeCompanion(rename.Undo, rename.Apply));
		}

		void AttachToUndo(DesignerSessionState edited, CodeCompanion companion)
		{
			var entries = undoStack.ToArray();
			var index = Array.FindIndex(entries, entry => ReferenceEquals(entry.Edited, edited));
			if (index < 0)
				return;
			entries[index] = entries[index] with { Companion = companion };
			undoStack.Clear();
			foreach (var entry in entries.Reverse())
				undoStack.Push(entry);
		}

		/// <summary>Creates or finds the code-behind method an event names, as the
		/// in-process designer did. The XAML attribute is a designer edit with its own undo
		/// entry; a method created now is attached to that entry, so the designer's Undo removes the
		/// binding and the empty method together and Redo restores both. Undo from the code editor
		/// still only affects that document's text.</summary>
		WpfEventMethod CreateEventMethod(DesignerEventInfo @event)
		{
			var xamlText = SD.FileService.GetOpenFile(PrimaryFile.FileName)?.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextEditor)) is ICSharpCode.SharpDevelop.Editor.ITextEditor editor
				? editor.Document.Text
				: System.IO.File.Exists(PrimaryFile.FileName) ? System.IO.File.ReadAllText(PrimaryFile.FileName) : null;
			var result = WpfCodeBehindHandlers.Ensure(PrimaryFile.FileName, xamlText, @event.Handler, EventHandlerSignature.EventArgsTypeName(@event.HandlerTypeName));
			return new WpfEventMethod(result.Name, edited => {
				// Only the entry of this very edit may carry the method: a later edit can have pushed another entry since.
				if (result.Generated is { } generated)
					AttachToUndo(edited, new CodeCompanion(() => generated.Undo(), () => generated.Redo()));
			}, result.Navigate, () => result.Generated?.Undo());
		}

		/// <summary>Marks the file dirty after any accepted mutation (bounds/add/delete/rename/
		/// property edit) and takes the new text - <see cref="WpfSurfaceDesignerControl.DocumentCommitted"/>. NOT wired off <see cref="DesignerSessionState.Version"/> comparisons: the
		/// DDP's <c>state.Version</c> is never actually bumped by a mutation RPC on this backend
		/// (see the event's own doc comment on <c>WpfSurfaceDesignerControl</c>), so a version-diff
		/// check silently never fires - this was a real bug, caught by
		/// <c>SelectControl_EditingContentInPropertiesPad_UpdatesAndSavesXaml</c> asserting
		/// <c>od.file.is-dirty</c> after a Properties-pad edit.</summary>
		async System.Threading.Tasks.Task OnDocumentCommittedAsync(DesignerSessionState state)
		{
			if (!state.Accepted)
				return;
			// A newer source text has been handed over while the host worked. It is about to replace this document.
			if (editGeneration != loadGeneration)
				return;
			// Update structural UI before any persistence work. Flush involves a child RPC and
			// must never leave the Outline stale when a Toolbox drop already returned a new tree.
			UpdateTasks(state.Diagnostics);
			UpdateOutline(state);
			// Undo/redo bookkeeping: the text as of just before this mutation becomes the entry
			// Undo restores; a fresh mutation always invalidates the redo stack. Skipped when
			// lastKnownGoodXaml is itself null, which only happens if a mutation somehow lands
			// before LoadInternal's own post-load flush completes.
			if (lastKnownGoodXaml != null)
			{
				undoStack.Push(new UndoEntry(lastKnownGoodXaml, Edited: state, Selection: surfaceControl?.SelectionBeforeEdit));
				redoStack.Clear();
			}
			// Until the text is here the edit counts as pending, and a save waits for it.
			missingTextError = "The design host has not returned it.";
			wasChangedInDesigner = true;
			this.PrimaryFile.MakeDirty();
			// Structural mutations (notably a Toolbox Menu drop) return a fresh DDP tree.
			// Keeping the old Outline here made the canvas and Outline disagree until a complete
			// reload, even though the drop had already committed successfully.
			var generation = loadGeneration;
			try
			{
				var text = await FlushCurrentXamlAsync(client!);
				if (generation != loadGeneration || IsDisposed)
					return;
				lastKnownGoodXaml = text;
				missingTextError = null;
				SourcePane.ShowText(PrimaryFile, this, text);
			}
			catch (Exception exception) when (generation == loadGeneration && !IsDisposed)
			{
				missingTextError = exception.Message;
				throw;
			}
			finally
			{
				CommandManager.InvalidateRequerySuggested();
			}
		}

		void OnHostRecovered(object? sender, DesignerSessionState state)
		{
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (IsDisposed || !ReferenceEquals(sender, client) || surfaceControl == null) return;
				surfaceControl.Show(state);
				if (state.Accepted) {
					UpdateTasks(state.Diagnostics);
					UpdateOutline(state);
					// The new host was opened with the text of the last edit that the old one accepted.
					if (missingTextError != null && client.RecoveryText is { } text) {
						lastKnownGoodXaml = text;
						missingTextError = null;
						SourcePane.ShowText(PrimaryFile, this, text);
					}
					if (sourceError != null)
						surfaceControl.ShowSourceIsUnfinished(sourceError);
				}
			});
		}

		void MakeCurrentView()
		{
			if (PrimaryFile.CurrentView is { } current && current != this && WorkbenchWindow is { } window)
				window.SwitchView(window.ViewContents.IndexOf(this));
		}

		/// <summary>Loads what was typed in the source before an edit is queued, so that the edit is made in the new text. In its turn
		/// the load would be behind it, and the edit would be lost.</summary>
		void ActivateForEdit()
		{
			try {
				MakeCurrentView();
			} catch (Exception exception) {
				// The edit tries it again in its turn and reports the reason.
				AddInLog.Log.Warn("WPF designer: activating the design before an edit failed: " + exception.Message);
			}
		}

		/// <summary>Makes this the view that saves the file, before an edit. In a split document the source pane may have been
		/// activated last; it would then save its own text and drop the edit without a word. Returns null, or why the edit must
		/// not be made: the source had changes, which are being loaded, or the window cannot activate this view.</summary>
		string? TakeOverFile()
		{
			var generation = loadGeneration;
			MakeCurrentView();
			string? refusal = null;
			if (PrimaryFile.CurrentView is { } active && active != this)
				refusal = ResourceService.GetString("WpfDesign.Status.SourceIsActive");
			else if (generation != loadGeneration || (inFlightSourceText != null && !inFlightTextSent))
				refusal = ResourceService.GetString("WpfDesign.Status.SourceTakenOver");
			else if (sourceError != null)
				refusal = SourceErrorText(sourceError);
			else if (lastLoadedSourceText == null)
				// The load that this edit waited for has failed; the host may still have the design before it.
				refusal = ResourceService.GetString("WpfDesign.Status.OperationRejected");
			if (refusal != null)
				SD.StatusBar.SetMessage(refusal);
			editGeneration = loadGeneration;
			return refusal;
		}

		/// <summary>The current text, inside a turn of the surface's queue. When the host went down after an edit it had accepted,
		/// the recovery text has that edit.</summary>
		async System.Threading.Tasks.Task<string> FlushCurrentXamlAsync(WpfSurfaceHostClient host)
		{
			try
			{
				var edit = await host.FlushAsync(documentVersion);
				if ((edit.Files.FirstOrDefault(f => f.FileName == PrimaryFile.FileName.ToString()) ?? edit.Files.FirstOrDefault()) is { } file)
					return file.Text;
			}
			catch (Exception exception) when (!host.IsAlive && host.RecoveryText != null)
			{
				AddInLog.Log.Warn("WPF designer: the host ended before it returned the text; using the recovery text. " + exception.Message);
			}
			return host.RecoveryText ?? throw new InvalidOperationException("The WPF design host returned no text.");
		}

		/// <summary>Restores a previously-flushed whole-document XAML text via
		/// <c>session/update</c> (the same RPC every document reload already uses) - see the
		/// undoStack/redoStack fields' own doc comment for why this is the right level for WPF's
		/// undo, matching what WinForms already does.</summary>
		void OnUndoRedoRequested(object? sender, bool undo)
		{
			if (undo)
				Undo();
			else
				Redo();
		}

		public void Undo() => commands.Execute("Undo");
		public void Redo() => commands.Execute("Redo");

		bool StartUndoRedo(bool undo)
		{
			ReportUndoRedo(UndoRedoAsync(undo));
			return true;
		}

		async void ReportUndoRedo(System.Threading.Tasks.Task step)
		{
			try
			{
				await step;
			}
			catch (Exception exception)
			{
				if (IsDisposed || exception is OperationCanceledException)
					return;
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		System.Threading.Tasks.Task UndoRedoAsync(bool undo) => surfaceControl!.RunInTurnAsync(async () => {
			var (from, to) = undo ? (undoStack, redoStack) : (redoStack, undoStack);
			if (from.Count == 0 || TakeOverFile() != null)
				return false;
			var generation = loadGeneration;
			var control = surfaceControl!;
			// The step back must have the text it leaves.
			if (missingTextError != null || lastKnownGoodXaml == null)
				throw new InvalidOperationException("The WPF designer does not have the text of the last change. " + missingTextError);
			var entry = from.Peek();
			var snapshot = CreateSnapshot(++documentVersion);
			var primary = snapshot.Files.FirstOrDefault(f => f.FileName == snapshot.PrimaryFileName);
			if (primary != null)
				primary.Text = entry.Xaml;
			var state = await control.UpdateAsync(snapshot);
			// A newer source text has been handed over meanwhile, and the stacks belong to it.
			if (generation != loadGeneration)
				return false;
			var selected = control.SelectedElementIds.ToArray();
			control.Show(state, idsMoved: true);
			if (!state.Accepted)
				throw new WpfDesignerLoadException(state.Error);
			from.Pop();
			to.Push(new UndoEntry(lastKnownGoodXaml, entry.Companion, Selection: entry.Selection == null ? null : selected));
			lastKnownGoodXaml = entry.Xaml;
			wasChangedInDesigner = true;
			UpdateTasks(state.Diagnostics);
			UpdateOutline(state);
			// The Properties pad reads a snapshot: show it the values that the step brought back.
			if (entry.Selection is { Count: > 0 } selection)
				control.SelectAfterStep(selection);
			else
				OnSelectionChanged(control, EventArgs.Empty);
			PrimaryFile.MakeDirty();
			SourcePane.ShowText(PrimaryFile, this, entry.Xaml);
			savedText.SteppedTo(entry.Xaml);
			CommandManager.InvalidateRequerySuggested();
			if (undo)
				entry.Companion?.Undo();
			else
				entry.Companion?.Redo();
			return true;
		}, isEdit: true);

		#region Property editor / Outline

		readonly PropertyContainer propertyContainer = new PropertyContainer();

		public PropertyContainer PropertyContainer => propertyContainer;

		void InitWpfToolbox()
		{
			SD.ProjectService.ProjectItemAdded += OnReferenceAdded;
			AddProjectControls();
		}

		void OnReferenceAdded(object sender, ProjectItemEventArgs e)
		{
			if (!(e.ProjectItem is ReferenceProjectItem)) return;
			if (e.Project != SD.ProjectService.FindProjectContainingFile(Files[0].FileName)) return;
			AddProjectControls();
		}

		async void AddProjectControls()
		{
			try {
				var project = SD.ProjectService.FindProjectContainingFile(PrimaryFile.FileName);
				if (project != null) {
					toolboxScopes = await WpfToolbox.Instance.AddProjectControlsAsync(GetManagedAssemblyPath(project), project.FileName.ToString(), ReferenceOutputs(project));
					WpfToolbox.Instance.Update(this, toolboxScopes);
				}
			} catch (Exception exception) {
				AddInLog.Log.Error("WPF designer: finding the controls of the project for the Toolbox failed", exception);
			}
		}

		// A new control of the project is there after a build.
		void OnBuildFinished(object? sender, EventArgs e) => SD.MainThread.InvokeAsyncAndForget(() => {
			if (IsDisposed || surfaceControl is not { } control)
				return;
			AddProjectControls();
			control.RunAfterDrag(() => RefreshForNewBuild(control));
		});

		/// <summary>Shows the design with the assemblies of the last build. The text, the undo history and the selection stay.</summary>
		async void RefreshForNewBuild(WpfSurfaceDesignerControl control)
		{
			try {
				var failedBefore = await control.RunInTurnAsync(async () => {
					// A load that has begun takes the new files itself, or its turn has ended with them.
					if (IsDisposed || control != surfaceControl || inFlightSourceText != null)
						return false;
					var before = shownBuild;
					var snapshot = CreateSnapshot(documentVersion + 1);
					if (shownBuild == before)
						return false;
					// Perhaps the build has just brought what the page did not load without.
					if (lastLoadedSourceText == null || sourceError != null) {
						lastLoadedSourceText = null;
						return true;
					}
					if (missingTextError != null || lastKnownGoodXaml == null)
						return false;
					var generation = loadGeneration;
					documentVersion++;
					SetPrimaryText(snapshot, lastKnownGoodXaml);
					var state = await control.UpdateAsync(snapshot);
					if (generation != loadGeneration || IsDisposed)
						return false;
					control.Show(state);
					if (!state.Accepted)
						return false;
					shownErrors = TypedSource.ErrorsOf(state);
					UpdateTasks(state.Diagnostics);
					UpdateOutline(state);
					// The Properties pad reads a snapshot, and a control can have new properties.
					OnSelectionChanged(control, EventArgs.Empty);
					return false;
				});
				if (failedBefore && !IsDisposed && control == surfaceControl)
					LoadAgain();
			} catch (Exception exception) {
				// The design stays as it is.
				if (!IsDisposed && exception is not OperationCanceledException)
					AddInLog.Log.Error("WPF designer: showing the design with the new build failed", exception);
			}
		}

		#endregion

		string[] toolboxScopes = Array.Empty<string>();

		public object ToolsContent => WpfToolbox.Instance.ShowFor(this, toolboxScopes);

		public override void Dispose()
		{
			Application.Current.DispatcherUnhandledException -= OnDispatcherUnhandledException;
			projectReloaded.Dispose();
			SD.BuildService.BuildFinished -= OnProjectChanged;
			SD.BuildService.BuildFinished -= OnBuildFinished;
			SharedToolbox.Instance.ItemInvoked -= OnToolboxItemInvoked;
			outline.SelectionCommitted -= OnOutlineSelectionCommitted;
			typedSource.Dispose();
			savedText.Dispose();
			CloseSession();

			base.Dispose();
		}

		readonly DocumentOutlineControl outline = new DocumentOutlineControl { IconSelector = WpfToolbox.GetIcon };
		readonly DesignerSelectionController shellSelection = new DesignerSelectionController();

		void UpdateOutline(DesignerSessionState state)
		{
			shellSelection.UpdateTree(state.Tree);
			outline.SetRoots(shellSelection.Roots);
			if (!outlineSubscribed)
			{
				outline.SelectionCommitted += OnOutlineSelectionCommitted;
				outline.CommandTarget = () => surfaceControl;
				outline.DesignTimeFlagToggled += (_, toggled) => surfaceControl?.SetDesignTimeFlag(toggled.Node.Id, toggled.Flag, toggled.Value);
				outline.AllowElementMoves = true;
				outline.MoveRequested += (_, move) => surfaceControl?.MoveInto(move.Node.Id, move.Target.Id, move.After?.Id);
				outline.MoveManyRequested += (_, move) => surfaceControl?.MoveInto(move.Nodes.Select(node => node.Id).ToArray(), move.Target.Id, move.After?.Id);
				outline.AllowElementCopies = true;
				outline.CopyRequested += (_, copy) => surfaceControl?.CopyInto(copy.Node.Id, copy.Target.Id, copy.After?.Id);
				outlineSubscribed = true;
			}
		}

		bool outlineSubscribed;
		bool syncingOutlineSelection;

		void OnOutlineSelectionCommitted(object sender, EventArgs e)
		{
			if (syncingOutlineSelection)
				return;
			// Outline -> design surface: the surface owns selection; route the pick through the
			// same single-selection path as a surface click.
			shellSelection.Select(outline.SelectedNodes.Select(node => node.Id));
			surfaceControl?.SelectElementIds(shellSelection.SelectedIds);
		}

		/// <summary>The DESIGNER's own element tree, matching what
		/// <c>FormsDesignerViewContent</c> and <c>WinUIXamlDesignerViewContent</c> both return
		/// (each simply hands back its own outline). This used to walk the sibling views and
		/// return the SOURCE editor's outline instead - a leftover from the old in-process
		/// designer, which had no outline of its own - so in the former tab model the Outline
		/// pad showed the XAML text editor's LSP symbol list rather than the designed element
		/// tree, and the tree built in <see cref="UpdateOutline"/> was never displayed at all.
		/// In the side-by-side workbench the Outline pad keeps this tree even when the source pane
		/// has focus; the source outline remains available to source-only documents.</summary>
		public object OutlineContent => outline;
	}

	/// <summary>Thrown when the child rejects <c>session/open</c>/<c>session/update</c> (e.g. a
	/// XAML parse error) - caught by <see cref="WpfViewContent.LoadInternal"/> the same way the
	/// old in-process load's catch-all did, showing <see cref="WpfDocumentError"/> instead of
	/// leaving the view half-loaded.</summary>
	[Serializable]
	public class WpfDesignerLoadException : Exception
	{
		public WpfDesignerLoadException(string message) : base(message) { }
	}
}
