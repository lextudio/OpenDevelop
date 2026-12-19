#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using DocumentId = ICSharpCode.SharpDevelop.LanguageServices.DocumentId;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// What a language server adds to the text of one editor view: the other occurrences of the symbol at the caret, links
	/// to follow with Ctrl+Click, and hints between the characters. Everything is asked for after a pause in typing and
	/// moves with the text until the next answer; a file without a language server shows nothing.
	/// </summary>
	sealed class LanguageServerDecorations : IBackgroundRenderer, IDisposable
	{
		sealed class Link : TextSegment { public required DocumentLink Value; }
		sealed class Hint { public required ITextAnchor Anchor; public required InlayHint Value; }

		// A server may still be loading its workspace when the file opens, and nothing tells when it is done.
		static readonly TimeSpan[] rechecks = { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15) };
		static readonly Brush highlightBrush = CreateBrush();

		readonly CodeEditorView view;
		readonly TextView textView;
		readonly LinkGenerator linkGenerator;
		readonly HintGenerator hintGenerator;
		readonly DispatcherTimer caretTimer, textTimer;
		TextDocument? document;
		TextSegmentCollection<TextSegment>? highlights;
		TextSegmentCollection<Link>? links;
		IReadOnlyList<Hint> hints = Array.Empty<Hint>();
		ILanguageServerFeatures? features;
		CancellationTokenSource? caretRequest, textRequest;
		int rechecked;
		bool disposed;

		public LanguageServerDecorations(CodeEditorView view)
		{
			this.view = view;
			textView = view.TextArea.TextView;
			linkGenerator = new LinkGenerator(this);
			hintGenerator = new HintGenerator(this);
			textView.BackgroundRenderers.Add(this);
			textView.ElementGenerators.Insert(0, linkGenerator);
			textView.ElementGenerators.Add(hintGenerator);
			caretTimer = CreateTimer(TimeSpan.FromMilliseconds(300), RefreshHighlightsAsync);
			textTimer = CreateTimer(TimeSpan.FromMilliseconds(700), RefreshTextAsync);
			view.TextArea.Caret.PositionChanged += OnCaretMoved;
			textView.DocumentChanged += OnDocumentReplaced;
			OnDocumentReplaced(null, EventArgs.Empty);
		}

		static DispatcherTimer CreateTimer(TimeSpan delay, Func<Task> refresh)
		{
			var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = delay };
			timer.Tick += async (_, _) => {
				timer.Stop();
				try {
					await refresh();
				} catch (OperationCanceledException) {
				} catch (Exception ex) {
					ICSharpCode.Core.LoggingService.Warn("Language server decorations failed. " + ex.Message);
				}
			};
			return timer;
		}

		static Brush CreateBrush()
		{
			// Half-transparent gray reads on a light and on a dark background.
			var brush = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));
			brush.Freeze();
			return brush;
		}

		internal int HighlightCount => highlights?.Count ?? 0;
		internal IEnumerable<string> LinkTexts => links?.Select(link => document!.GetText(link)) ?? Array.Empty<string>();
		internal IEnumerable<string> HintTexts => hints.Select(hint => hint.Value.Text);

		void OnDocumentReplaced(object? sender, EventArgs e)
		{
			if (document != null)
				document.Changed -= OnTextChanged;
			document = textView.Document;
			highlights = document == null ? null : new TextSegmentCollection<TextSegment>(document);
			links = document == null ? null : new TextSegmentCollection<Link>(document);
			hints = Array.Empty<Hint>();
			if (document != null)
				document.Changed += OnTextChanged;
			rechecked = 0;
			Restart(textTimer, TimeSpan.FromMilliseconds(700));
		}

		void OnTextChanged(object? sender, DocumentChangeEventArgs e)
		{
			ClearHighlights();
			textRequest?.Cancel();
			rechecked = rechecks.Length;
			Restart(textTimer, TimeSpan.FromMilliseconds(700));
		}

		void OnCaretMoved(object? sender, EventArgs e)
		{
			caretRequest?.Cancel();
			// Inside a highlighted occurrence the answer would be the same.
			if (highlights?.FindSegmentsContaining(view.TextArea.Caret.Offset).Any() == true)
				return;
			ClearHighlights();
			if (CodeEditorOptions.Instance.HighlightSymbol)
				Restart(caretTimer, caretTimer.Interval);
		}

		public void OnOptionsChanged()
		{
			ClearHighlights();
			Restart(caretTimer, caretTimer.Interval);
			Restart(textTimer, TimeSpan.FromMilliseconds(50));
		}

		void Restart(DispatcherTimer timer, TimeSpan delay)
		{
			timer.Stop();
			timer.Interval = delay;
			if (!disposed)
				timer.Start();
		}

		void ClearHighlights()
		{
			if (highlights is not { Count: > 0 })
				return;
			highlights.Clear();
			textView.InvalidateLayer(Layer);
		}

		/// <summary>The file's server with the current text, or null.</summary>
		async Task<(ILanguageServerFeatures Features, DocumentId Id)?> SynchronizeAsync(CancellationToken cancellationToken)
		{
			features = null;
			if (LargeFileMode.IsOn(document))
				return null;
			if (view.Adapter?.FileName is not { } fileName || document == null || SD.GetService<LanguageServiceRegistry>() is not { } registry
				|| !registry.TryGetService(fileName, out var service) || service is not ILanguageServerFeatures found)
				return null;
			var id = new DocumentId(fileName);
			await service.UpsertDocumentAsync(id, document.Text, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			features = found;
			return (found, id);
		}

		async Task RefreshHighlightsAsync()
		{
			caretRequest?.Cancel();
			if (disposed || !CodeEditorOptions.Instance.HighlightSymbol)
				return;
			var token = (caretRequest = new CancellationTokenSource()).Token;
			var shown = document;
			if (await SynchronizeAsync(token) is not { } server)
				return;
			var spans = await server.Features.GetDocumentHighlightsAsync(server.Id, view.TextArea.Caret.Offset, token);
			if (token.IsCancellationRequested || disposed || document != shown || highlights == null)
				return;
			highlights.Clear();
			foreach (var span in spans) {
				var segment = new TextSegment { StartOffset = ToOffset(span.Start), EndOffset = ToOffset(span.End) };
				if (segment.Length > 0)
					highlights.Add(segment);
			}
			textView.InvalidateLayer(Layer);
		}

		async Task RefreshTextAsync()
		{
			textRequest?.Cancel();
			if (disposed)
				return;
			var token = (textRequest = new CancellationTokenSource()).Token;
			var shown = document;
			if (await SynchronizeAsync(token) is { } server) {
				var newLinks = await server.Features.GetDocumentLinksAsync(server.Id, token);
				var newHints = CodeEditorOptions.Instance.ShowInlayHints
					? await server.Features.GetInlayHintsAsync(server.Id, token) : Array.Empty<InlayHint>();
				if (token.IsCancellationRequested || disposed || document != shown || links == null)
					return;
				// The answer covers the whole document and mostly repeats what is shown: only the lines whose links or
				// hints differ are built again. Redrawing the view for any answer rebuilt every line after each edit.
				var oldLinks = links.Select(LinkKey).ToArray();
				var oldHints = HintKeys(hints);
				links.Clear();
				foreach (var link in newLinks) {
					int start = ToOffset(link.Span.Start), end = ToOffset(link.Span.End);
					// An element of the text cannot go over a line end.
					if (end > start && document!.GetLineByOffset(start).EndOffset >= end)
						links.Add(new Link { StartOffset = start, EndOffset = end, Value = link });
				}
				hints = newHints.Select(hint => new Hint { Anchor = document!.CreateAnchor(ToOffset(hint.Position)), Value = hint })
					.OrderBy(hint => hint.Anchor.Offset).ToArray();
				var changed = DecorationDifference.ChangedOffsets(oldLinks, links.Select(LinkKey));
				changed.AddRange(DecorationDifference.ChangedOffsets(oldHints, HintKeys(hints)));
				foreach (int offset in changed) {
					int lineNumber = document!.GetLineByOffset(Math.Min(offset, document.TextLength)).LineNumber;
					// Null for a line the view does not hold, and for one this loop has already redrawn.
					if (textView.GetVisualLine(lineNumber) is { } visualLine)
						textView.Redraw(visualLine);
				}
			}
			if (!disposed && !token.IsCancellationRequested && rechecked < rechecks.Length)
				Restart(textTimer, rechecks[rechecked++]);
		}

		// A link is drawn from its range; the rest is what a click on it uses.
		static (int Offset, (int End, string? Target, string? ToolTip, object? Data) Item) LinkKey(Link link)
			=> (link.StartOffset, (link.EndOffset, link.Value.Target, link.Value.ToolTip, link.Value.Data));

		// Hints at one offset are drawn together, in order: the position among them is part of what is drawn.
		static List<(int Offset, (int Ordinal, string Text, bool PaddingLeft, bool PaddingRight) Item)> HintKeys(IReadOnlyList<Hint> hints)
		{
			var keys = new List<(int, (int, string, bool, bool))>(hints.Count);
			int previous = -1, ordinal = 0;
			foreach (var hint in hints) {
				if (hint.Anchor.IsDeleted)
					continue;
				int offset = hint.Anchor.Offset;
				ordinal = offset == previous ? ordinal + 1 : 0;
				previous = offset;
				keys.Add((offset, (ordinal, hint.Value.Text, hint.Value.PaddingLeft, hint.Value.PaddingRight)));
			}
			return keys;
		}

		int ToOffset(TextPosition position)
		{
			if (position.Line > document!.LineCount)
				return document.TextLength;
			var line = document.GetLineByNumber(Math.Max(1, position.Line));
			return Math.Min(line.Offset + Math.Max(1, position.Column) - 1, line.EndOffset);
		}

		public KnownLayer Layer => KnownLayer.Selection;

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			if (highlights is not { Count: > 0 } || textView.VisualLines.Count == 0)
				return;
			int start = textView.VisualLines[0].FirstDocumentLine.Offset;
			int end = textView.VisualLines[^1].LastDocumentLine.EndOffset;
			var builder = new BackgroundGeometryBuilder { CornerRadius = 1, AlignToWholePixels = true };
			foreach (var segment in highlights.FindOverlappingSegments(start, end - start)) {
				builder.AddSegment(textView, segment);
				builder.CloseFigure();
			}
			if (builder.CreateGeometry() is { } geometry)
				drawingContext.DrawGeometry(highlightBrush, null, geometry);
		}

		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			caretTimer.Stop();
			textTimer.Stop();
			caretRequest?.Cancel();
			textRequest?.Cancel();
			view.TextArea.Caret.PositionChanged -= OnCaretMoved;
			textView.DocumentChanged -= OnDocumentReplaced;
			if (document != null)
				document.Changed -= OnTextChanged;
			textView.BackgroundRenderers.Remove(this);
			textView.ElementGenerators.Remove(linkGenerator);
			textView.ElementGenerators.Remove(hintGenerator);
		}

		sealed class LinkGenerator : VisualLineElementGenerator
		{
			readonly LanguageServerDecorations owner;
			public LinkGenerator(LanguageServerDecorations owner) => this.owner = owner;

			public override int GetFirstInterestedOffset(int startOffset)
				=> owner.links?.FindFirstSegmentWithStartAfter(startOffset)?.StartOffset ?? -1;

			public override VisualLineElement? ConstructElement(int offset)
			{
				var link = owner.links?.FindFirstSegmentWithStartAfter(offset);
				if (link == null || link.StartOffset != offset || link.Length == 0 || link.EndOffset > CurrentContext.VisualLine.LastDocumentLine.EndOffset)
					return null;
				return new LinkText(CurrentContext.VisualLine, link.Length, owner, link.Value);
			}
		}

		sealed class LinkText : VisualLineLinkText
		{
			readonly LanguageServerDecorations owner;
			readonly DocumentLink link;

			public LinkText(VisualLine line, int length, LanguageServerDecorations owner, DocumentLink link) : base(line, length)
			{
				this.owner = owner;
				this.link = link;
			}

			protected override bool LinkIsClickable() => (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

			protected override void OnMouseDown(MouseButtonEventArgs e)
			{
				if (e.ChangedButton != MouseButton.Left || e.Handled || !LinkIsClickable() || owner.features is not { } features)
					return;
				e.Handled = true;
				LanguageServerLinks.OpenAsync(features, link).FireAndForget();
			}

			protected override VisualLineText CreateInstance(int length) => new LinkText(ParentVisualLine, length, owner, link);
		}

		sealed class HintGenerator : VisualLineElementGenerator
		{
			readonly LanguageServerDecorations owner;
			public HintGenerator(LanguageServerDecorations owner) => this.owner = owner;

			public override int GetFirstInterestedOffset(int startOffset)
			{
				foreach (var hint in owner.hints)
					if (!hint.Anchor.IsDeleted && hint.Anchor.Offset >= startOffset)
						return hint.Anchor.Offset;
				return -1;
			}

			public override VisualLineElement? ConstructElement(int offset)
			{
				// Hints at the same place share one element: a second one of length 0 there would never be asked for.
				var here = owner.hints.Where(hint => !hint.Anchor.IsDeleted && hint.Anchor.Offset == offset).Select(hint => hint.Value).ToArray();
				if (here.Length == 0)
					return null;
				var text = string.Concat(here.Select(hint => (hint.PaddingLeft ? " " : "") + hint.Text + (hint.PaddingRight ? " " : "")));
				var properties = CurrentContext.GlobalTextRunProperties;
				return new InlineObjectElement(0, new TextBlock {
					Text = text,
					FontFamily = properties.Typeface.FontFamily,
					FontSize = properties.FontRenderingEmSize * 0.85,
					Foreground = properties.ForegroundBrush,
					Opacity = 0.6,
					IsHitTestVisible = false,
				});
			}
		}
	}
}
