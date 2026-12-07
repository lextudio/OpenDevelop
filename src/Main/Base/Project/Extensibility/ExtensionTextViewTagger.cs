using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's tagger (<see cref="TextViewTaggerProvider"/>) in one editor: asks for the document's marker tags when
	/// attached and again <see cref="UpdateDelay"/> after the last edit, and shows them as the editor's text markers,
	/// replacing the previous ones. Tags of a text that changed meanwhile are dropped.
	/// </summary>
	public sealed class ExtensionTextViewTagger : ITextEditorExtension
	{
		/// <summary>Gets a tagger's tags; installed at startup next to the tool window session factory.</summary>
		public static Func<Type, TextViewTaggerTarget, CancellationToken, Task<IReadOnlyList<TextMarkerTag>>> TagsFactory { get; set; }

		public static readonly TimeSpan UpdateDelay = TimeSpan.FromMilliseconds(500);

		readonly List<ITextMarker> markers = new List<ITextMarker>();
		ITextEditor editor;
		TextArea textArea;
		ITextMarkerService markerService;
		DispatcherTimer timer;
		CancellationTokenSource pending;
		int version;

		public ExtensionTextViewTagger(Type providerType)
		{
			ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
		}

		public Type ProviderType { get; }

		/// <summary>Completes when the latest request has been applied (or dropped).</summary>
		public Task Updated { get; private set; } = Task.CompletedTask;

		/// <summary>The markers shown now.</summary>
		public IReadOnlyList<ITextMarker> Markers => markers;

		public void Attach(ITextEditor editor)
		{
			this.editor = editor ?? throw new ArgumentNullException(nameof(editor));
			markerService = (editor.Document as IServiceProvider)?.GetService(typeof(ITextMarkerService)) as ITextMarkerService
				?? editor.GetService(typeof(ITextMarkerService)) as ITextMarkerService;
			textArea = editor.GetService(typeof(TextArea)) as TextArea;
			if (markerService == null || textArea?.Document == null)
				return; // nothing to mark in
			timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = UpdateDelay };
			timer.Tick += (_, _) => {
				timer.Stop();
				Update();
			};
			textArea.Document.TextChanged += OnTextChanged;
			Update();
		}

		void OnTextChanged(object sender, EventArgs e)
		{
			version++;
			timer.Stop();
			timer.Start();
		}

		void Update()
		{
			var factory = TagsFactory;
			if (factory == null || textArea?.Document == null)
				return;
			pending?.Cancel();
			var cancellation = pending = new CancellationTokenSource();
			int requested = version;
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
				if (cancellation.IsCancellationRequested || requested != version || markerService == null)
					return; // detached, or the text changed: a newer request follows
				Apply(tags);
			}).Task;
		}

		void Apply(IReadOnlyList<TextMarkerTag> tags)
		{
			RemoveMarkers();
			int length = textArea.Document.TextLength;
			foreach (TextMarkerTag tag in tags) {
				if (tag.Range.Start > length || tag.Range.End > length)
					continue;
				ITextMarker marker = markerService.Create(tag.Range.Start, tag.Range.Length);
				switch (tag.Kind) {
					case TextMarkerKind.Error:
						marker.MarkerTypes = TextMarkerTypes.SquigglyUnderline | TextMarkerTypes.LineInScrollBar;
						marker.MarkerColor = Colors.Red;
						break;
					case TextMarkerKind.Warning:
						marker.MarkerTypes = TextMarkerTypes.SquigglyUnderline | TextMarkerTypes.LineInScrollBar;
						marker.MarkerColor = Colors.Green;
						break;
					case TextMarkerKind.Suggestion:
						// Not DottedUnderline: under LibreWPF its dashed pen makes ProGPU's native stroke query fail while
						// hit testing the text view ("Native stroke query failed"), which crashes the IDE.
						marker.MarkerTypes = TextMarkerTypes.NormalUnderline;
						marker.MarkerColor = Colors.Gray;
						break;
					default:
						marker.BackgroundColor = Color.FromArgb(0x60, 0xFF, 0xE0, 0x60);
						break;
				}
				marker.ToolTip = tag.ToolTip;
				marker.Tag = this;
				markers.Add(marker);
			}
		}

		void RemoveMarkers()
		{
			foreach (ITextMarker marker in markers)
				markerService.Remove(marker);
			markers.Clear();
		}

		public void Detach()
		{
			pending?.Cancel();
			timer?.Stop();
			if (textArea?.Document != null)
				textArea.Document.TextChanged -= OnTextChanged;
			if (markerService != null)
				RemoveMarkers();
			markerService = null;
			textArea = null;
			editor = null;
		}
	}
}
