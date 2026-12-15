#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// Parameter help of a language server in the editor's insight window: the overloads of the call at the caret, the active
	/// parameter in bold. It follows the caret, and closes when the server finds no call there any more.
	/// </summary>
	static class SignatureHelp
	{
		sealed class Session
		{
			public CancellationTokenSource? Cancellation;
			public IInsightWindow? Window;
		}

		static readonly ConditionalWeakTable<ITextEditor, Session> sessions = new();

		public static async void Show(ITextEditor editor, ILanguageService service, ILanguageServerFeatures features)
		{
			if (!CodeCompletionOptions.InsightEnabled)
				return;
			var session = sessions.GetValue(editor, _ => new Session());
			session.Cancellation?.Cancel();
			var cancellation = session.Cancellation = new CancellationTokenSource();
			try {
				var documentId = new DocumentId(editor.FileName);
				SignatureHelpResult? help;
				int offset;
				do {
					offset = editor.Caret.Offset;
					await service.UpsertDocumentAsync(documentId, editor.Document.Text, cancellation.Token);
					help = await features.GetSignatureHelpAsync(documentId, offset, cancellation.Token);
					if (cancellation.IsCancellationRequested)
						return;
				} while (editor.Caret.Offset != offset); // typed on meanwhile, before a window follows the caret
				if (help == null) {
					session.Window?.Close();
					return;
				}
				var items = help.Signatures.Select(signature => new Item(signature)).ToArray();
				if (session.Window is { } open && open == editor.ActiveInsightWindow) {
					Update(open, items, help.ActiveSignature);
					return;
				}
				var window = editor.ShowInsightWindow(items);
				if (window == null)
					return;
				session.Window = window;
				window.SelectedItem = items[help.ActiveSignature];
				window.CaretPositionChanged += (_, _) => {
					if (session.Window == window)
						Show(editor, service, features);
				};
				window.Closed += (_, _) => {
					if (session.Window != window)
						return;
					session.Window = null;
					session.Cancellation?.Cancel();
				};
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				LoggingService.Warn("Parameter help failed. " + ex.Message);
			} finally {
				if (session.Cancellation == cancellation)
					session.Cancellation = null;
				cancellation.Dispose();
			}
		}

		// The overload the user picked with the arrow keys stays while the server does not choose another one.
		static void Update(IInsightWindow window, Item[] items, int active)
		{
			var shown = window.Items.OfType<Item>().ToArray();
			if (shown.Length == items.Length && shown.Zip(items).All(pair => pair.First.Signature.Label == pair.Second.Signature.Label)) {
				for (int i = 0; i < items.Length; i++)
					shown[i].Signature = items[i].Signature;
				return;
			}
			window.Items.Clear();
			foreach (var item in items)
				window.Items.Add(item);
			window.SelectedItem = items[active];
		}

		internal sealed class Item : IInsightItem
		{
			SignatureInfo signature;

			public Item(SignatureInfo signature) => this.signature = signature;

			public SignatureInfo Signature {
				get => signature;
				set {
					if (signature == value)
						return;
					signature = value;
					PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Header)));
					PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Content)));
				}
			}

			public event PropertyChangedEventHandler? PropertyChanged;

			public object Header {
				get {
					var text = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };
					int start = signature.ParameterStart, length = signature.ParameterLength;
					text.Inlines.Add(new Run(signature.Label.Substring(0, start)));
					text.Inlines.Add(new Run(signature.Label.Substring(start, length)) { FontWeight = FontWeights.Bold });
					text.Inlines.Add(new Run(signature.Label.Substring(start + length)));
					return text;
				}
			}

			public object? Content {
				get {
					var documentation = string.Join("\n\n", new[] { signature.ParameterDocumentation, signature.Documentation }.Where(d => !string.IsNullOrWhiteSpace(d)));
					return documentation.Length == 0 ? null : LanguageServerCompletionItem.CreateMarkdownView(documentation);
				}
			}
		}
	}
}
