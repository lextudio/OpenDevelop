using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's tagger (<see cref="TextViewTaggerProvider"/>) in one editor, whose tags it shows as the editor's text
	/// markers. A provider that creates a <see cref="TextViewTagger"/> gets one for the editor, which is sent each edit and
	/// replaces the tags of the ranges it looked at. Any other provider is asked for all the document's tags when attached
	/// and again <see cref="UpdateDelay"/> after the last edit. Tags of a text that changed meanwhile are moved to the
	/// current text by their tracking modes, as VS translates a TrackingTextRange.
	/// </summary>
	public sealed class ExtensionTextViewTagger : ITextEditorExtension, IOpenLensAnchorProvider
	{
		/// <summary>Gets a tagger's tags; installed at startup next to the tool window session factory.</summary>
		public static Func<Type, TextViewTaggerTarget, CancellationToken, Task<IReadOnlyList<TextMarkerTag>>> TagsFactory { get; set; }

		/// <summary>Creates an editor's <see cref="TextViewTagger"/>; installed with <see cref="TagsFactory"/>.</summary>
		public static Func<Type, TextViewSnapshot, Action<TextViewTagsUpdate>, Task<ITextViewTaggerSession>> SessionFactory { get; set; }

		public static readonly TimeSpan UpdateDelay = TimeSpan.FromMilliseconds(500);

		/// <summary>How long edits are collected before a <see cref="TextViewTagger"/> is told, also while the user keeps typing.</summary>
		public static readonly TimeSpan ChangeDelay = TimeSpan.FromMilliseconds(50);

		// A tag shown now: its range follows the text.
		sealed class ShownTag : TextSegment
		{
			public TextMarkerTag Tag;
			public ITextMarker Marker; // null for a CodeLens tag
		}

		readonly bool incremental;
		TextSegmentCollection<ShownTag> shown;
		ITextViewTaggerSession session;
		// The document's versions the session was told, by the number it knows them as.
		readonly List<ITextSourceVersion> versions = new List<ITextSourceVersion>();
		// Taggers created in a row that never gave a tag: one that ends its process each time is not started for every edit.
		int fruitlessSessions;
		const int MaxFruitlessSessions = 3;
		ITextEditor editor;
		TextArea textArea;
		ITextMarkerService markerService;
		DispatcherTimer timer;
		CancellationTokenSource pending;
		int version;

		public ExtensionTextViewTagger(Type providerType)
		{
			ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
			incremental = TextViewTaggerSession.CreatesTaggers(providerType);
		}

		public Type ProviderType { get; }

		/// <summary>Completes when the latest request has been applied (or dropped).</summary>
		public Task Updated { get; private set; } = Task.CompletedTask;

		/// <summary>The markers shown now.</summary>
		public IReadOnlyList<ITextMarker> Markers => shown == null ? Array.Empty<ITextMarker>() : shown.Where(t => t.Marker != null).Select(t => t.Marker).ToList();

		/// <summary>The CodeLens anchors of the tagger's latest <see cref="TextMarkerKind.CodeLens"/> tags.</summary>
		public IReadOnlyList<OpenLensAnchor> CodeLensAnchors => codeLensAnchors;

		IReadOnlyList<OpenLensAnchor> codeLensAnchors = Array.Empty<OpenLensAnchor>();
		IDisposable anchorRegistration;
		string fileName;

		public string Id => "extension-tagger:" + ProviderType.FullName;

		public bool CanHandle(OpenLensDocumentContext context)
			=> fileName != null && string.Equals(context.FileName, fileName, StringComparison.OrdinalIgnoreCase);

		public Task<IReadOnlyList<OpenLensAnchor>> GetAnchorsAsync(OpenLensDocumentContext context, OpenLensRange? requestedRange, CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<OpenLensAnchor>>(codeLensAnchors.Select(a => a with { DocumentVersion = context.DocumentVersion }).ToList());

		/// <summary>
		/// The OpenLens anchors of <paramref name="tags"/>' CodeLens tags in <paramref name="document"/>: one at the start of
		/// each tag's range, identified by its unique identifier (or its offset), with its kind when OpenLens knows it, its properties and its project.
		/// </summary>
		public static IReadOnlyList<OpenLensAnchor> ToAnchors(string providerName, string fileName, ICSharpCode.AvalonEdit.Document.TextDocument document, IEnumerable<TextMarkerTag> tags)
		{
			var anchors = new List<OpenLensAnchor>();
			var documentId = new DocumentId(fileName);
			foreach (TextMarkerTag tag in tags) {
				if (tag.CodeLens is not { } codeLens || tag.Range.Start > document.TextLength || tag.Range.End > document.TextLength)
					continue;
				var start = document.GetLocation(tag.Range.Start);
				var end = document.GetLocation(tag.Range.End);
				string kindName = codeLens.Kind.Name;
				int dot = kindName.IndexOf('.');
				if (!Enum.TryParse(dot > 0 ? kindName.Substring(0, dot) : kindName, out OpenLensAnchorKind kind))
					kind = OpenLensAnchorKind.Other;
				string id = string.IsNullOrEmpty(codeLens.UniqueIdentifier) ? "@" + tag.Range.Start : codeLens.UniqueIdentifier;
				anchors.Add(new OpenLensAnchor(providerName + ":" + id, documentId,
					new OpenLensRange(new TextSpan(new TextPosition(start.Line, start.Column), new TextPosition(end.Line, end.Column))),
					kind, codeLens.Description, string.IsNullOrEmpty(codeLens.UniqueIdentifier) ? null : codeLens.UniqueIdentifier, 0,
					Properties: codeLens.Properties is { Count: > 0 } properties ? new Dictionary<string, string>(properties) : null,
					ProjectGuid: codeLens.ProjectGuid == Guid.Empty ? null : codeLens.ProjectGuid,
					ShowPlaceholder: codeLens.DisplayBeforeCreatingCodeLenses));
			}
			return anchors;
		}

		public void Attach(ITextEditor editor)
		{
			this.editor = editor ?? throw new ArgumentNullException(nameof(editor));
			fileName = editor.FileName?.ToString();
			markerService = (editor.Document as IServiceProvider)?.GetService(typeof(ITextMarkerService)) as ITextMarkerService
				?? editor.GetService(typeof(ITextMarkerService)) as ITextMarkerService;
			textArea = editor.GetService(typeof(TextArea)) as TextArea;
			if (markerService == null || textArea?.Document == null)
				return; // nothing to mark in
			shown = new TextSegmentCollection<ShownTag>(textArea.Document);
			timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = incremental ? ChangeDelay : UpdateDelay };
			timer.Tick += (_, _) => {
				timer.Stop();
				if (incremental)
					SendChanges();
				else
					Update();
			};
			textArea.Document.TextChanged += OnTextChanged;
			ExtensionClassificationColors.Changed += OnColorsChanged;
			if (incremental)
				OpenSession();
			else
				Update();
		}

		// The Fonts and Colors page changed a classification's colors: draw the tags again.
		void OnColorsChanged(object sender, EventArgs e)
		{
			if (incremental)
				Replace(null, shown.Select(CurrentTag).ToList());
			else
				Update();
		}

		static TextMarkerTag CurrentTag(ShownTag shown) => shown.Tag with { Range = new OpenDevelop.Extensibility.Editor.TextRange(shown.StartOffset, shown.Length) };

		void OnTextChanged(object sender, EventArgs e)
		{
			version++;
			if (!incremental)
				timer.Stop();
			if (!timer.IsEnabled)
				timer.Start();
		}

		// Creates the editor's tagger with the text as it is now.
		void OpenSession()
		{
			var factory = SessionFactory;
			if (factory == null || textArea?.Document == null || fruitlessSessions >= MaxFruitlessSessions)
				return;
			fruitlessSessions++;
			pending?.Cancel();
			var cancellation = pending = new CancellationTokenSource();
			session = null;
			versions.Clear();
			versions.Add(textArea.Document.Version);
			var view = new TextViewSnapshot(new TextDocumentSnapshot(fileName, textArea.Document.Text), Selection, textArea.Caret.Offset);
			Updated = SD.JoinableTaskFactory.RunAsync(async () => {
				ITextViewTaggerSession opened;
				try {
					await TaskScheduler.Default;
					opened = await factory(ProviderType, view, update => SD.MainThread.InvokeAsyncAndForget(() => {
						if (!cancellation.IsCancellationRequested)
							ApplyUpdate(update);
					})).ConfigureAwait(false);
				} catch (Exception ex) {
					LoggingService.Warn("Tagger " + ProviderType.FullName + " failed: " + ex.Message);
					return;
				}
				_ = opened.Completion.ContinueWith(t => LoggingService.Warn("Tagger " + ProviderType.FullName + " failed: " + t.Exception.GetBaseException().Message),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				if (cancellation.IsCancellationRequested) {
					opened.Dispose(); // the editor closed meanwhile
					return;
				}
				session = opened;
				SendChanges();
			}).Task;
		}

		OpenDevelop.Extensibility.Editor.TextRange Selection
			=> textArea.Selection.SurroundingSegment is { } selection ? new OpenDevelop.Extensibility.Editor.TextRange(selection.Offset, selection.Length)
				: new OpenDevelop.Extensibility.Editor.TextRange(textArea.Caret.Offset, 0);

		// Tells the tagger the edits made since it was told last.
		void SendChanges()
		{
			if (session == null || textArea?.Document == null)
				return; // told once it is open
			var current = textArea.Document.Version;
			var edits = versions[versions.Count - 1].GetChangesTo(current)
				.Select(c => new OpenDevelop.Extensibility.Editor.TextEdit(new OpenDevelop.Extensibility.Editor.TextRange(c.Offset, c.RemovalLength), c.InsertedText.Text)).ToList();
			if (edits.Count == 0)
				return;
			if (session.Completion.IsCompleted) {
				// Its process ended, or it could not be created: start over with the text as it is.
				OpenSession();
				return;
			}
			versions.Add(current);
			session.Change(versions.Count - 1, edits, Selection, textArea.Caret.Offset);
		}

		void ApplyUpdate(TextViewTagsUpdate update)
		{
			if (markerService == null || update.Version >= versions.Count)
				return;
			fruitlessSessions = 0;
			var changes = versions[update.Version].GetChangesTo(textArea.Document.Version).ToList();
			var ranges = Translate(update.Ranges.Select(r => new TextMarkerTag(r, TextMarkerKind.Highlight) { TrackingMode = TextRangeTrackingMode.EdgeInclusive }).ToList(), changes)
				.Select(t => t.Range).ToList();
			Replace(ranges, Translate(update.Tags, changes));
		}

		void Update()
		{
			var factory = TagsFactory;
			if (factory == null || textArea?.Document == null)
				return;
			pending?.Cancel();
			var cancellation = pending = new CancellationTokenSource();
			int requested = version;
			ICSharpCode.AvalonEdit.Document.ITextSourceVersion requestedVersion = textArea.Document.Version;
			var target = new TextViewTaggerTarget(editor.FileName?.ToString(), textArea.Document.Text);
			Updated = SD.JoinableTaskFactory.RunAsync(async () => {
				IReadOnlyList<TextMarkerTag> tags;
				try {
					await TaskScheduler.Default;
					tags = await factory(ProviderType, target, cancellation.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) {
					return;
				} catch (Exception ex) {
					LoggingService.Warn("Tagger " + ProviderType.FullName + " failed: " + ex.Message);
					return;
				}
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				if (cancellation.IsCancellationRequested || markerService == null)
					return; // detached, or replaced by a newer request
				if (requested != version) {
					// The user typed meanwhile: show the tags where the edits moved them until the next request answers.
					var current = textArea.Document.Version;
					if (requestedVersion == null || current == null || !requestedVersion.BelongsToSameDocumentAs(current))
						return;
					tags = Translate(tags, requestedVersion.GetChangesTo(current).ToList());
				}
				Replace(null, tags);
			}).Task;
		}

		/// <summary>
		/// <paramref name="tags"/> of a text moved through <paramref name="changes"/> made to it since, each edge as its
		/// tag's <see cref="TextMarkerTag.TrackingMode"/> says (VS's TrackingTextRange.TranslateTo).
		/// </summary>
		public static IReadOnlyList<TextMarkerTag> Translate(IReadOnlyList<TextMarkerTag> tags, IReadOnlyList<ICSharpCode.AvalonEdit.Document.TextChangeEventArgs> changes)
		{
			if (changes.Count == 0)
				return tags;
			const ICSharpCode.AvalonEdit.Document.AnchorMovementType Before = ICSharpCode.AvalonEdit.Document.AnchorMovementType.BeforeInsertion;
			const ICSharpCode.AvalonEdit.Document.AnchorMovementType After = ICSharpCode.AvalonEdit.Document.AnchorMovementType.AfterInsertion;
			var result = new List<TextMarkerTag>(tags.Count);
			foreach (TextMarkerTag tag in tags) {
				var (startMode, endMode) = tag.TrackingMode switch {
					TextRangeTrackingMode.EdgeInclusive => (Before, After),
					TextRangeTrackingMode.EdgePositive => (After, After),
					TextRangeTrackingMode.EdgeNegative => (Before, Before),
					_ => (After, Before),
				};
				int start = tag.Range.Start, end = tag.Range.End;
				foreach (var change in changes) {
					start = change.GetNewOffset(start, startMode);
					end = Math.Max(start, change.GetNewOffset(end, endMode));
				}
				result.Add(start == tag.Range.Start && end == tag.Range.End ? tag : tag with { Range = new OpenDevelop.Extensibility.Editor.TextRange(start, end - start) });
			}
			return result;
		}

		/// <summary>Whether an update of <paramref name="range"/> replaces a tag at <paramref name="tag"/>: they share text, or one is empty and they touch.</summary>
		public static bool Replaces(OpenDevelop.Extensibility.Editor.TextRange range, OpenDevelop.Extensibility.Editor.TextRange tag)
			=> range.OverlapsWith(tag) || (range.IsEmpty || tag.IsEmpty) && range.IntersectsWith(tag);

		// Shows tags in place of those of the ranges, or of all for null ranges.
		void Replace(IReadOnlyList<OpenDevelop.Extensibility.Editor.TextRange> ranges, IReadOnlyList<TextMarkerTag> tags)
		{
			var replaced = ranges == null ? shown.ToList()
				: ranges.SelectMany(r => shown.FindOverlappingSegments(r.Start, r.Length).Where(t => Replaces(r, CurrentTag(t).Range))).Distinct().ToList();
			foreach (ShownTag tag in replaced)
				Remove(tag);
			bool codeLens = ranges == null || replaced.Any(t => t.Marker == null);
			int length = textArea.Document.TextLength;
			foreach (TextMarkerTag tag in tags) {
				if (tag.Range.Start > length || tag.Range.End > length)
					continue;
				ITextMarker marker = null;
				if (tag.Kind == TextMarkerKind.CodeLens)
					codeLens = true; // an anchor, not a marker
				else
					marker = CreateMarker(tag);
				shown.Add(new ShownTag { StartOffset = tag.Range.Start, Length = tag.Range.Length, Tag = tag, Marker = marker });
			}
			if (codeLens)
				ApplyCodeLens(shown.Where(t => t.Marker == null).Select(CurrentTag).ToList());
		}

		void Remove(ShownTag tag)
		{
			shown.Remove(tag);
			if (tag.Marker != null)
				markerService.Remove(tag.Marker);
		}

		ITextMarker CreateMarker(TextMarkerTag tag)
		{
			ITextMarker marker = markerService.Create(tag.Range.Start, tag.Range.Length);
			if (tag.Kind == TextMarkerKind.Error) {
				marker.MarkerTypes = TextMarkerTypes.SquigglyUnderline | TextMarkerTypes.LineInScrollBar;
				marker.MarkerColor = Colors.Red;
			} else if (tag.Kind == TextMarkerKind.Warning) {
				marker.MarkerTypes = TextMarkerTypes.SquigglyUnderline | TextMarkerTypes.LineInScrollBar;
				marker.MarkerColor = Colors.Green;
			} else if (tag.Kind == TextMarkerKind.Suggestion) {
				marker.MarkerTypes = TextMarkerTypes.DottedUnderline;
				marker.MarkerColor = Colors.Gray;
			} else if (tag.Kind == TextMarkerKind.Classification) {
				ApplyClassification(marker, tag, IsDarkBackground());
			} else if (tag.Kind == TextMarkerKind.Styled) {
				var look = MarkerStyleLook(tag, IsDarkBackground());
				if (look.Background != null)
					marker.BackgroundColor = look.Background;
				if (marker is ITextMarkerBorder box) {
					box.ZIndex = tag.MarkerStyle?.ZIndex ?? 0;
					if (look.Border is Color boxColor) {
						box.BorderColor = boxColor;
						box.BorderThickness = tag.MarkerStyle?.BorderThickness ?? 1;
						box.BorderDashes = Dashes(tag.MarkerStyle?.BorderDashStyle ?? OpenDevelop.Extensibility.Editor.PenDashStyle.Solid);
					}
				} else if (look.Border is Color border) {
					// An editor without boxes: a solid underline.
					marker.MarkerTypes = TextMarkerTypes.NormalUnderline;
					marker.MarkerColor = border;
				}
			} else {
				marker.BackgroundColor = Color.FromArgb(0x60, 0xFF, 0xE0, 0x60);
			}
			marker.ToolTip = tag.ToolTip;
			marker.Tag = this;
			return marker;
		}

		/// <summary>
		/// Colors classified text: an extension type's own style colors and text style, else the palette color of its name or
		/// of its first parent classification.
		/// </summary>
		public static void ApplyClassification(ITextMarker marker, TextMarkerTag tag, bool dark)
		{
			var look = ClassificationLook(tag, dark);
			marker.ForegroundColor = look.Foreground;
			if (look.Background != null)
				marker.BackgroundColor = look.Background;
			if (look.Weight != null)
				marker.FontWeight = look.Weight;
			if (look.Style != null)
				marker.FontStyle = look.Style;
			if (marker is ITextMarkerFont font && ClassificationFont(tag) is var (family, size) && (family != null || size != null)) {
				if (family != null)
					font.FontFamily = SD.GetService<IFontService>()?.ResolveFamily(family) ?? new FontFamily(family);
				font.FontSize = size;
			}
		}

		/// <summary>The font family name and size (in device-independent pixels) an extension classification's style asks for.</summary>
		public static (string Family, double? Size) ClassificationFont(TextMarkerTag tag)
			=> (tag.ClassificationStyle?.FontFamily?.Name, tag.ClassificationStyle?.FontSize * 96.0 / 72.0);

		/// <summary>How a classification tag is drawn on a light or dark editor (see <see cref="ApplyClassification"/>).</summary>
		public static (Color? Foreground, Color? Background, FontWeight? Weight, FontStyle? Style) ClassificationLook(TextMarkerTag tag, bool dark)
		{
			ClassificationColors? colors = tag.ClassificationStyle?.ColorsFor(dark);
			Color? foreground = ToColor(colors?.ForegroundColor) ?? ClassificationColor(tag.Classification, dark) ?? ClassificationColor(tag.BaseClassification, dark);
			Color? background = ToColor(colors?.BackgroundColor);
			// A user-visible style is listed on the Fonts and Colors page, whose colors replace the extension's.
			if (tag.ClassificationStyle is { IsUserVisible: true } visible && !string.IsNullOrWhiteSpace(tag.Classification)) {
				ExtensionClassificationColors.Register(tag.Classification, visible.DisplayName);
				foreground = ExtensionClassificationColors.Override(tag.Classification, false) ?? foreground;
				background = ExtensionClassificationColors.Override(tag.Classification, true) ?? background;
			}
			OpenDevelop.Extensibility.Editor.TextStyle style = tag.ClassificationStyle?.TextStyle ?? OpenDevelop.Extensibility.Editor.TextStyle.None;
			return (WithOpacity(foreground, tag.ClassificationStyle?.ForegroundOpacity), WithOpacity(background, tag.ClassificationStyle?.BackgroundOpacity),
				(style & OpenDevelop.Extensibility.Editor.TextStyle.Bold) != 0 ? FontWeights.Bold : null,
				(style & OpenDevelop.Extensibility.Editor.TextStyle.Italic) != 0 ? FontStyles.Italic : null);
		}

		/// <summary>The dash and gap lengths of a VS pen dash style, as WPF's DashStyles; null for a solid line.</summary>
		public static double[] Dashes(OpenDevelop.Extensibility.Editor.PenDashStyle style) => style.Name switch {
			"dash" => new double[] { 2, 2 },
			"dot" => new double[] { 0, 2 },
			"dashDot" => new double[] { 2, 2, 0, 2 },
			"dashDotDot" => new double[] { 2, 2, 0, 2, 0, 2 },
			_ => null,
		};

		/// <summary>How a styled tag is drawn on a light or dark editor: its style's background, and its border color (a box around the text).</summary>
		public static (Color? Background, Color? Border) MarkerStyleLook(TextMarkerTag tag, bool dark)
		{
			OpenDevelop.Extensibility.Editor.TextMarkerColors? colors = tag.MarkerStyle?.ColorsFor(dark);
			// A zero thickness draws no border.
			bool border = !(tag.MarkerStyle?.BorderThickness <= 0);
			return (ToColor(colors?.BackgroundColor), border ? ToColor(colors?.BorderColor) : null);
		}

		// A style's opacity (0 to 1, VS's ForegroundOpacity / BackgroundOpacity) as the color's alpha; null keeps it opaque.
		static Color? WithOpacity(Color? color, double? opacity)
			=> color is { } c && opacity is double o && !double.IsNaN(o) ? Color.FromArgb((byte)Math.Round(Math.Clamp(o, 0, 1) * 255), c.R, c.G, c.B) : color;

		/// <summary>An RGB color as is; a system color as the platform's current one (WPF's SystemColors); null for none.</summary>
		public static Color? ToColor(UIColor color)
		{
			if (color == null)
				return null;
			if (color.TryGetRgb(out byte r, out byte g, out byte b))
				return Color.FromRgb(r, g, b);
			return color.TryGetSysColor(out uint index) ? SystemColor(index) : null;
		}

		// GetSysColor indices (winuser.h COLOR_*) to WPF's system colors; null for an index WPF has no color for.
		static Color? SystemColor(uint index) => index switch {
			0 => SystemColors.ScrollBarColor,
			1 => SystemColors.DesktopColor,
			2 => SystemColors.ActiveCaptionColor,
			3 => SystemColors.InactiveCaptionColor,
			4 => SystemColors.MenuColor,
			5 => SystemColors.WindowColor,
			6 => SystemColors.WindowFrameColor,
			7 => SystemColors.MenuTextColor,
			8 => SystemColors.WindowTextColor,
			9 => SystemColors.ActiveCaptionTextColor,
			10 => SystemColors.ActiveBorderColor,
			11 => SystemColors.InactiveBorderColor,
			12 => SystemColors.AppWorkspaceColor,
			13 => SystemColors.HighlightColor,
			14 => SystemColors.HighlightTextColor,
			15 => SystemColors.ControlColor,
			16 => SystemColors.ControlDarkColor,
			17 => SystemColors.GrayTextColor,
			18 => SystemColors.ControlTextColor,
			19 => SystemColors.InactiveCaptionTextColor,
			20 => SystemColors.ControlLightLightColor,
			21 => SystemColors.ControlDarkDarkColor,
			22 => SystemColors.ControlLightColor,
			23 => SystemColors.InfoTextColor,
			24 => SystemColors.InfoColor,
			26 => SystemColors.HotTrackColor,
			27 => SystemColors.GradientActiveCaptionColor,
			28 => SystemColors.GradientInactiveCaptionColor,
			29 => SystemColors.MenuHighlightColor,
			30 => SystemColors.MenuBarColor,
			_ => null,
		};

		/// <summary>
		/// The color of a known classification type in the Light+ or Dark+ palette (the editor's default themes); null (the
		/// text keeps its color) for other types.
		/// </summary>
		public static Color? ClassificationColor(string classification, bool dark)
		{
			switch (classification?.ToLowerInvariant()) {
				case "keyword":
				case "preprocessor keyword":
					return dark ? Color.FromRgb(0x56, 0x9C, 0xD6) : Color.FromRgb(0x00, 0x00, 0xFF);
				case "comment":
					return dark ? Color.FromRgb(0x6A, 0x99, 0x55) : Color.FromRgb(0x00, 0x80, 0x00);
				case "excluded code":
					return Colors.Gray;
				case "string":
				case "literal":
					return dark ? Color.FromRgb(0xCE, 0x91, 0x78) : Color.FromRgb(0xA3, 0x15, 0x15);
				case "number":
					return dark ? Color.FromRgb(0xB5, 0xCE, 0xA8) : Color.FromRgb(0x09, 0x86, 0x58);
				case "type":
					return dark ? Color.FromRgb(0x4E, 0xC9, 0xB0) : Color.FromRgb(0x26, 0x7F, 0x99);
				case "identifier":
				case "symbol definition":
				case "symbol reference":
					return dark ? Color.FromRgb(0x9C, 0xDC, 0xFE) : Color.FromRgb(0x00, 0x10, 0x80);
				default:
					return null;
			}
		}

		// A theme with light text on a dark background.
		bool IsDarkBackground()
		{
			if (textArea?.Foreground is SolidColorBrush brush) {
				Color c = brush.Color;
				return 0.299 * c.R + 0.587 * c.G + 0.114 * c.B >= 128;
			}
			return false;
		}

		// Offers the CodeLens tags as OpenLens anchors while attached; the open editor's lenses are discovered again.
		void ApplyCodeLens(IReadOnlyList<TextMarkerTag> tags)
		{
			var anchors = fileName == null ? Array.Empty<OpenLensAnchor>() : ToAnchors(Id, fileName, textArea.Document, tags);
			if (anchors.Count == 0 && codeLensAnchors.Count == 0)
				return;
			codeLensAnchors = anchors;
			var registry = SD.GetService<OpenLensProviderRegistry>();
			if (registry == null)
				return;
			anchorRegistration ??= registry.RegisterAnchorProvider(this);
			registry.RequestRefresh(new OpenLensRefreshEventArgs(documentId: new DocumentId(fileName)));
		}

		public void Detach()
		{
			pending?.Cancel();
			session?.Dispose();
			session = null;
			timer?.Stop();
			ExtensionClassificationColors.Changed -= OnColorsChanged;
			if (anchorRegistration != null) {
				anchorRegistration.Dispose();
				anchorRegistration = null;
				if (fileName != null)
					SD.GetService<OpenLensProviderRegistry>()?.RequestRefresh(new OpenLensRefreshEventArgs(documentId: new DocumentId(fileName)));
			}
			codeLensAnchors = Array.Empty<OpenLensAnchor>();
			if (textArea?.Document != null)
				textArea.Document.TextChanged -= OnTextChanged;
			if (shown != null) {
				foreach (ShownTag tag in shown.ToList())
					Remove(tag);
				shown = null;
			}
			markerService = null;
			textArea = null;
			editor = null;
		}
	}
}
