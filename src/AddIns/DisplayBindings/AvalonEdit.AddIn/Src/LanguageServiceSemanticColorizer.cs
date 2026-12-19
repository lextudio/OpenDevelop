using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using SemanticLanguageService = ICSharpCode.SharpDevelop.LanguageServices.ILanguageService;

namespace ICSharpCode.AvalonEdit.AddIn
{
	// Backend-agnostic semantic overlay. Roslyn and LSP both enter through ILanguageService and
	// return the same SemanticToken DTO; only token vocabulary-to-theme mapping belongs here.
	sealed class LanguageServiceSemanticColorizer : DocumentColorizingTransformer, IDisposable
	{
		readonly TextDocument document;
		readonly TextView textView;
		readonly string fileName;
		readonly LanguageServiceRegistry registry;
		readonly IWorkspaceTrustService trust;
		CancellationTokenSource refreshCancellation = new();
		// Ordered by offset, so a line only looks at the tokens tokenIndex finds for it.
		ColoredToken[] tokens = Array.Empty<ColoredToken>();
		TokenRangeIndex tokenIndex = TokenRangeIndex.Empty;
		// What each built line was coloured with, so new tokens redraw only the lines they change.
		readonly LineSignatureMap<DocumentLine> drawn = new LineSignatureMap<DocumentLine>();
		// Resolved once per colorizer: CodeEditor builds a new one when the syntax or IDE theme changes.
		SemanticTokenPalette palette;
		bool dark;
		bool disposed;
		readonly IDisposable workspaceChangedSubscription;
		readonly IDisposable classificationsChangedSubscription;
		// The framework selected for a project with several (its symbols decide which #if branches are on); null otherwise.
		string targetFramework;
		bool targetFrameworkKnown;

		LanguageServiceSemanticColorizer(TextDocument document, TextView textView, string fileName, LanguageServiceRegistry registry)
		{
			this.document = document;
			this.textView = textView;
			this.fileName = fileName;
			this.registry = registry;
			trust = SD.GetService<IWorkspaceTrustService>();
			if (trust != null)
				trust.TrustChanged += TrustChanged;
			document.Changed += DocumentChanged;
			workspaceChangedSubscription = MessageBus<LanguageWorkspaceChangedMessageEventArgs>.Subscribe((_, _) => ProjectChanged());
			classificationsChangedSubscription = MessageBus<LanguageClassificationsChangedMessageEventArgs>.Subscribe(ClassificationsChanged);
			ProjectTargetFrameworkService.ActiveTargetFrameworkChanged += ActiveTargetFrameworkChanged;
			ScheduleRefresh();
		}

		public static LanguageServiceSemanticColorizer Create(TextDocument document, TextView textView, string fileName)
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null)
				return null;
			return new LanguageServiceSemanticColorizer(document, textView, fileName, registry);
		}

		void TrustChanged(object sender, EventArgs e)
		{
			void Update() {
				if (disposed) return;
				SetTokens(Array.Empty<ColoredToken>());
				drawn.Clear();
				textView.Redraw();
				ScheduleRefresh();
			}
			if (textView.Dispatcher.CheckAccess()) Update();
			else _ = textView.Dispatcher.BeginInvoke(new Action(Update));
		}

		void ActiveTargetFrameworkChanged(object sender, ProjectTargetFrameworkChangedEventArgs e)
		{
			if (textView.Dispatcher.CheckAccess()) ProjectChanged();
			else _ = textView.Dispatcher.BeginInvoke(new Action(ProjectChanged));
		}

		// The same text means something else now (other symbols, references or framework). The shown colours stay until the new ones are there.
		void ProjectChanged()
		{
			if (disposed) return;
			targetFrameworkKnown = false;
			ScheduleRefresh();
		}

		// The language service says which project has the file: IProjectService does not know the files of a project with
		// several frameworks, whose evaluation without one lists no Compile items.
		void UpdateTargetFramework(WorkspaceDocumentInfo info)
		{
			if (targetFrameworkKnown || info?.ProjectFilePath == null)
				return;
			targetFrameworkKnown = true;
			var projectFile = FileName.Create(info.ProjectFilePath);
			var project = SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(p => p.FileName == projectFile);
			targetFramework = project != null && ProjectTargetFrameworkService.GetTargetFrameworks(project).Count > 1
				? ProjectTargetFrameworkService.GetActiveTargetFramework(project) : null;
		}

		void DocumentChanged(object sender, DocumentChangeEventArgs e) => ScheduleRefresh();

		// The service found new classifications for this file on its own (a C/C++ server's inactive regions).
		void ClassificationsChanged(object sender, LanguageClassificationsChangedMessageEventArgs e)
		{
			if (!FileUtility.IsEqualFileName(e.FileName, fileName))
				return;
			void Refresh() {
				if (!disposed)
					ScheduleRefresh();
			}
			if (textView.Dispatcher.CheckAccess()) Refresh();
			else _ = textView.Dispatcher.BeginInvoke(new Action(Refresh));
		}

		void ScheduleRefresh()
		{
			refreshCancellation.Cancel();
			refreshCancellation.Dispose();
			refreshCancellation = new CancellationTokenSource();
			var cancellationToken = refreshCancellation.Token;
			if (!WorkspaceTrust.IsAllowed(TrustCapability.SemanticAnalysis) || LargeFileMode.IsOn(document))
				return;
			long trustEpoch = WorkspaceTrust.CaptureEpoch();
			_ = textView.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () => {
				try {
					await Task.Delay(150, cancellationToken);
					// Again: the file may have been loaded since this was scheduled.
					if (LargeFileMode.IsOn(document) || !registry.TryGetService(fileName, out var languageService)) return;
					var text = document.Text;
					var documentId = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(fileName);
					await languageService.UpsertDocumentAsync(documentId, text, cancellationToken);
					cancellationToken.ThrowIfCancellationRequested();
					if (!WorkspaceTrust.IsCurrent(trustEpoch, TrustCapability.SemanticAnalysis)) return;
					UpdateTargetFramework(languageService.GetWorkspaceDocumentInfo(documentId));
					IReadOnlyList<SemanticToken> semanticTokens = Array.Empty<SemanticToken>();
					if (targetFramework != null)
						semanticTokens = await languageService.GetSemanticTokensAsync(new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(fileName, targetFramework), cancellationToken);
					// Nothing: the project is not loaded for that framework (yet).
					if (semanticTokens.Count == 0)
						semanticTokens = await languageService.GetSemanticTokensAsync(documentId, cancellationToken);
					if (cancellationToken.IsCancellationRequested || !WorkspaceTrust.IsCurrent(trustEpoch, TrustCapability.SemanticAnalysis))
						return;
					if (palette == null) {
						dark = IdeThemeService.CurrentTheme == IdeThemeService.Dark;
						palette = SemanticTokenPalette.Current;
					}
					SetTokens(semanticTokens.Select(token => ConvertToken(token)).Where(token => token.Length > 0 && token.Style != null).ToArray());
					RedrawChangedLines();
				}
				catch (OperationCanceledException) { }
				catch (Exception ex) { AddInLog.Log.Warn("Semantic highlighting failed for '" + fileName + "'. " + ex.Message); }
			}));
		}

		ColoredToken ConvertToken(SemanticToken token)
		{
			try {
				var start = document.GetOffset(token.Span.Start.Line, token.Span.Start.Column);
				var end = document.GetOffset(token.Span.End.Line, token.Span.End.Column);
				return new ColoredToken(start, Math.Max(0, end - start), palette.Get(token.Type, dark), token.Type == "excludedCode");
			}
			catch (ArgumentOutOfRangeException) {
				return default;
			}
		}

		/// <summary>
		/// Stores the tokens in offset order with their index. Language services send them in that order; a stable
		/// sort keeps the order of tokens that start together, which decides which of them is applied last.
		/// </summary>
		void SetTokens(ColoredToken[] newTokens)
		{
			var offsets = new int[newTokens.Length];
			for (int i = 0; i < newTokens.Length; i++)
				offsets[i] = newTokens[i].Offset;
			if (!TokenRangeIndex.IsOrdered(offsets))
				newTokens = newTokens.OrderBy(token => token.Offset).ToArray();
			// Reused for the end offsets.
			for (int i = 0; i < newTokens.Length; i++)
				offsets[i] = newTokens[i].Offset + newTokens[i].Length;
			tokens = newTokens;
			tokenIndex = TokenRangeIndex.Create(offsets);
		}

		/// <summary>
		/// The tokens arrive for the whole document after every edit, and nearly all of them say what the lines
		/// already show. Redrawing the view for them rebuilt every line on screen on each typed character; only the
		/// lines whose colours differ from what they were built with are built again.
		/// </summary>
		void RedrawChangedLines()
			=> ChangedLineRedraw.Redraw(textView, drawn, line => Signature(line.Offset, line.Offset + line.Length));

		/// <summary>What ColorizeLine does to the line at these offsets, as one number: each token's place in the line and its style.</summary>
		long Signature(int lineStart, int lineEnd)
		{
			long signature = LineSignatureMap<DocumentLine>.Empty;
			var lineTokens = tokens;
			for (int i = tokenIndex.FirstEndingAfter(lineStart); i < lineTokens.Length && lineTokens[i].Offset < lineEnd; i++) {
				var token = lineTokens[i];
				var start = Math.Max(lineStart, token.Offset);
				var end = Math.Min(lineEnd, token.Offset + token.Length);
				if (start < end) {
					signature = LineSignatureMap<DocumentLine>.Add(signature, ((long)(start - lineStart) << 32) | (uint)(end - lineStart));
					signature = LineSignatureMap<DocumentLine>.Add(signature,
						((long)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(token.Style) << 1) | (token.IsExcludedCode ? 1L : 0L));
				}
			}
			return signature;
		}

		protected override void ColorizeLine(DocumentLine line)
		{
			// A document has far more tokens than a line; scanning them all for each visual line took most of the
			// time of building a line in a large file (doc/technotes/avalonedit-performance.md).
			int lineStart = line.Offset;
			var lineEnd = lineStart + line.Length;
			drawn.Record(line, Signature(lineStart, lineEnd));
			var lineTokens = tokens;
			for (int i = tokenIndex.FirstEndingAfter(lineStart); i < lineTokens.Length && lineTokens[i].Offset < lineEnd; i++) {
				var token = lineTokens[i];
				var start = Math.Max(lineStart, token.Offset);
				var end = Math.Min(lineEnd, token.Offset + token.Length);
				if (start < end) {
					var style = token.Style;
					ChangeLinePart(start, end, element => {
						element.TextRunProperties.SetForegroundBrush(style.Brush);
						if (style.Bold || token.IsExcludedCode) {
							// Code that is off also loses the bold and italic the grammar gave its words.
							var typeface = element.TextRunProperties.Typeface;
							element.TextRunProperties.SetTypeface(new Typeface(typeface.FontFamily, token.IsExcludedCode ? System.Windows.FontStyles.Normal : typeface.Style,
								style.Bold ? System.Windows.FontWeights.Bold : System.Windows.FontWeights.Normal, typeface.Stretch));
						}
					});
				}
			}
		}

		// The defaults, used when the syntax theme colours nothing for a token type (SemanticTokenPalette): the
		// palette is hardcoded per IDE theme: the original table used WPF named
		// light-theme brushes (Teal/DarkViolet/Blue...) which stay readable in Light but look
		// wrong on the dark workbench - e.g. method names in DarkViolet or XAML namespaces in
		// Blue. The dark table mirrors VS Code's Dark+ palette (type cyan #4EC9B0, method yellow
		// #DCDCAA, attribute light-blue #9CDCFE, string amber #CE9178, keyword medium-blue
		// #569CD6, comment green #6A9955). CodeEditor rebuilds the pipeline on IdeThemeService.
		// ThemeChanged, so switching themes re-resolves these brushes.
		static readonly Dictionary<string, Brush> LightBrushes = new(StringComparer.Ordinal) {
			["ReferenceTypes"] = Brushes.Teal,
			["ValueTypes"] = Brushes.DarkCyan,
			["MethodCall"] = Brushes.DarkViolet,
			["FieldAccess"] = Brushes.SaddleBrown,
			["xamlDelimiter"] = Brushes.DimGray,
			["xamlAttributeQuotes"] = Brushes.DimGray,
			["xamlName"] = Brushes.Teal,
			["xamlMarkupExtensionClass"] = Brushes.Teal,
			["xamlAttribute"] = Brushes.SaddleBrown,
			["xamlMarkupExtensionParameterName"] = Brushes.SaddleBrown,
			["xamlAttributeValue"] = Brushes.Brown,
			["xamlMarkupExtensionParameterValue"] = Brushes.Brown,
			["xamlText"] = Brushes.Brown,
			["xamlNamespacePrefix"] = Brushes.DarkCyan,
			["xamlKeyword"] = Brushes.Blue,
			["xamlComment"] = Brushes.Green,
			["namespace"] = Brushes.DarkCyan,
			["module"] = Brushes.DarkCyan,
			["class"] = Brushes.Teal,
			["struct"] = Brushes.Teal,
			["interface"] = Brushes.Teal,
			["enum"] = Brushes.Teal,
			["type"] = Brushes.Teal,
			["typeParameter"] = Brushes.DarkSlateGray,
			["function"] = Brushes.DarkViolet,
			["method"] = Brushes.DarkViolet,
			["macro"] = Brushes.DarkViolet,
			["property"] = Brushes.SaddleBrown,
			["field"] = Brushes.SaddleBrown,
			["event"] = Brushes.SaddleBrown,
			["parameter"] = Brushes.DarkGoldenrod,
			["variable"] = Brushes.DarkBlue,
			["keyword"] = Brushes.Blue,
			["modifier"] = Brushes.Blue,
			["string"] = Brushes.Brown,
			["number"] = Brushes.DarkGreen,
			["comment"] = Brushes.Green,
			["operator"] = Brushes.DarkSlateBlue,
			["excludedCode"] = Brushes.Gray
		};

		static readonly Dictionary<string, Brush> DarkBrushes = new(StringComparer.Ordinal) {
			["ReferenceTypes"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["ValueTypes"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["MethodCall"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["FieldAccess"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["xamlDelimiter"] = CreateBrush(0x80, 0x80, 0x80),
			["xamlAttributeQuotes"] = CreateBrush(0x80, 0x80, 0x80),
			["xamlName"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["xamlMarkupExtensionClass"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["xamlAttribute"] = CreateBrush(0x9C, 0xDC, 0xFE),
			["xamlMarkupExtensionParameterName"] = CreateBrush(0x9C, 0xDC, 0xFE),
			["xamlAttributeValue"] = CreateBrush(0xCE, 0x91, 0x78),
			["xamlMarkupExtensionParameterValue"] = CreateBrush(0xCE, 0x91, 0x78),
			["xamlText"] = CreateBrush(0xCE, 0x91, 0x78),
			["xamlNamespacePrefix"] = CreateBrush(0x9C, 0xDC, 0xFE),
			["xamlKeyword"] = CreateBrush(0x56, 0x9C, 0xD6),
			["xamlComment"] = CreateBrush(0x6A, 0x99, 0x55),
			["namespace"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["module"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["class"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["struct"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["interface"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["enum"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["type"] = CreateBrush(0x4E, 0xC9, 0xB0),
			["typeParameter"] = CreateBrush(0x9C, 0xDC, 0xFE),
			["function"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["method"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["macro"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["property"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["field"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["event"] = CreateBrush(0xDC, 0xDC, 0xAA),
			["parameter"] = CreateBrush(0x9C, 0xDC, 0xFE),
			["variable"] = CreateBrush(0x9C, 0xDC, 0xFE),
			["keyword"] = CreateBrush(0x56, 0x9C, 0xD6),
			["modifier"] = CreateBrush(0x56, 0x9C, 0xD6),
			["string"] = CreateBrush(0xCE, 0x91, 0x78),
			["number"] = CreateBrush(0xB5, 0xCE, 0xA8),
			["comment"] = CreateBrush(0x6A, 0x99, 0x55),
			["operator"] = CreateBrush(0xD4, 0xD4, 0xD4),
			["excludedCode"] = Brushes.Gray
		};

		static Brush CreateBrush(byte r, byte g, byte b)
		{
			var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}

		/// <summary>The brush the syntax theme in use gives a semantic token type (the LSP names: keyword, class, method...), or null.</summary>
		internal static Brush GetBrush(string type)
			=> SemanticTokenPalette.Current.Get(type, IdeThemeService.CurrentTheme == IdeThemeService.Dark)?.Brush;

		/// <summary>The fixed brush of a token type when the syntax theme has none.</summary>
		internal static Brush DefaultBrush(string type, bool dark)
		{
			// The C#-only token types take the table entry of their nearest LSP type.
			string key = type switch {
				"delegate" => "class",
				"extensionMethod" => "method",
				"enumMember" or "constant" => "field",
				"label" => "variable",
				_ => type,
			};
			return (dark ? DarkBrushes : LightBrushes).TryGetValue(key, out var brush) ? brush : null;
		}

		public void Dispose()
		{
			disposed = true;
			if (trust != null) trust.TrustChanged -= TrustChanged;
			document.Changed -= DocumentChanged;
			workspaceChangedSubscription.Dispose();
			classificationsChangedSubscription.Dispose();
			ProjectTargetFrameworkService.ActiveTargetFrameworkChanged -= ActiveTargetFrameworkChanged;
			refreshCancellation.Cancel();
			refreshCancellation.Dispose();
		}

		readonly record struct ColoredToken(int Offset, int Length, SemanticTokenStyle Style, bool IsExcludedCode);
	}
}
