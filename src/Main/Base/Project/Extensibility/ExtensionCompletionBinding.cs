using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Shows the completions of an extension's <see cref="CompletionSource"/>, which may run in the extension's own process.
	/// The source is asked asynchronously and beside the other bindings: this one never claims a key. Its list is shown when
	/// the caret is still in the word it was asked about and no other list, such as the language's, is open by then.
	/// </summary>
	public sealed class ExtensionCompletionBinding : ICodeCompletionBinding
	{
		/// <summary>Asks a source; installed at startup next to the tagger factories.</summary>
		public static Func<Type, CompletionRequest, CancellationToken, Task<CompletionListResult>> CompletionsFactory { get; set; }

		/// <summary>Asks a source for the text of the item (by list and index) the user chose.</summary>
		public static Func<Type, int, int, CancellationToken, Task<string>> InsertTextFactory { get; set; }

		readonly Func<Type> findType;
		readonly string[] extensions;
		readonly string fileNamePattern;
		readonly string triggerCharacters;
		readonly bool triggersOnWords;
		// One pending request per editor and source: the next one cancels it.
		readonly ConditionalWeakTable<ITextEditor, CancellationTokenSource> pending = new ConditionalWeakTable<ITextEditor, CancellationTokenSource>();

		public ExtensionCompletionBinding(Codon codon)
			: this(() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of completion source " + codon.Id),
				codon.Properties["extensions"], codon.Properties["fileNamePattern"], codon.Properties["triggerCharacters"],
				string.Equals(codon.Properties["triggersOnWords"], "true", StringComparison.OrdinalIgnoreCase))
		{
		}

		public ExtensionCompletionBinding(Func<Type> findType, string extensions, string fileNamePattern, string triggerCharacters, bool triggersOnWords)
		{
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			this.extensions = (extensions ?? string.Empty).Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
			this.fileNamePattern = fileNamePattern;
			this.triggerCharacters = triggerCharacters ?? string.Empty;
			this.triggersOnWords = triggersOnWords;
		}

		/// <summary>Completes when the latest request's list was shown (or dropped).</summary>
		public Task Completed { get; private set; } = Task.CompletedTask;

		public CodeCompletionKeyPressResult HandleKeyPress(ITextEditor editor, char ch) => CodeCompletionKeyPressResult.None;

		public bool HandleKeyPressed(ITextEditor editor, char ch)
		{
			if (AppliesTo(editor) && editor.SelectionLength == 0 && IsTrigger(editor, ch))
				Request(editor, ch);
			return false;
		}

		public bool CtrlSpace(ITextEditor editor)
		{
			if (AppliesTo(editor))
				Request(editor, null);
			return false;
		}

		bool AppliesTo(ITextEditor editor)
			=> editor != null && SDExtensibilityHost.IsDocumentFile(editor.FileName)
				&& TextEditorExtensionDoozer.CanAttach(extensions, fileNamePattern, editor.FileName);

		bool IsTrigger(ITextEditor editor, char ch)
		{
			if (triggerCharacters.IndexOf(ch) >= 0)
				return true;
			if (!triggersOnWords || !IsWordCharacter(ch))
				return false;
			int before = editor.Caret.Offset - 2;
			return before < 0 || !IsWordCharacter(editor.Document.GetCharAt(before));
		}

		internal static bool IsWordCharacter(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

		void Request(ITextEditor editor, char? typed)
		{
			if (pending.TryGetValue(editor, out CancellationTokenSource previous))
				previous.Cancel();
			var cancellation = new CancellationTokenSource();
			pending.AddOrUpdate(editor, cancellation);
			Completed = ShowAsync(editor, typed, cancellation.Token);
		}

		async Task ShowAsync(ITextEditor editor, char? typed, CancellationToken cancellationToken)
		{
			try {
				IDocument document = editor.Document;
				string fileName = editor.FileName;
				var snapshot = new TextDocumentSnapshot(fileName, document.Text);
				int position = editor.Caret.Offset;
				Type source = findType();
				CompletionListResult result = await CompletionsFactory(source, new CompletionRequest(snapshot, position, typed), cancellationToken);
				if (result == null || result.Items.Length == 0 || cancellationToken.IsCancellationRequested
					|| editor.Document != document || editor.FileName != fileName || editor.ActiveCompletionWindow != null)
					return;
				// What was typed while the source worked must continue the word.
				int typedSince = editor.Caret.Offset - position;
				if (typedSince < 0 || document.TextLength != snapshot.Length + typedSince)
					return;
				string now = document.Text;
				if (string.CompareOrdinal(now, 0, snapshot.Text, 0, position) != 0
					|| string.CompareOrdinal(now, position + typedSince, snapshot.Text, position, snapshot.Length - position) != 0
					|| !now.Substring(position, typedSince).All(c => IsWordCharacter(c) || result.WordCharacters.IndexOf(c) >= 0))
					return;
				var list = new ItemList(result.WordCharacters) {
					PreselectionLength = position + typedSince - result.Start,
					PostselectionLength = result.Start + result.Length - position,
				};
				list.Items.AddRange(result.Items.Select((item, index) => new Item(source, result.ListId, index, item)));
				ICompletionListWindow window = editor.ShowCompletionWindow(list);
				// The window's own width cuts long texts, such as namespace URIs.
				if (window != null && result.Items.Any(item => item.DisplayText.Length > 30))
					window.Width = double.NaN;
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			} catch (Exception ex) {
				LoggingService.Warn("A completion source failed for " + editor.FileName + ".", ex);
			}
		}

		sealed class ItemList : DefaultCompletionItemList
		{
			readonly string wordCharacters;

			public ItemList(string wordCharacters) => this.wordCharacters = wordCharacters;

			public override CompletionItemListKeyResult ProcessInput(char key)
				=> wordCharacters.IndexOf(key) >= 0 ? CompletionItemListKeyResult.NormalKey : base.ProcessInput(key);
		}

		sealed class Item : DefaultCompletionItem
		{
			readonly Type source;
			readonly int listId;
			readonly int index;
			readonly CompletionItemResult item;

			public Item(Type source, int listId, int index, CompletionItemResult item) : base(item.DisplayText)
			{
				this.source = source;
				this.listId = listId;
				this.index = index;
				this.item = item;
				Description = item.Description;
				if (!string.IsNullOrEmpty(item.Image))
					Image = SD.ResourceService.GetImage(item.Image);
			}

			public override void Complete(CompletionContext context)
			{
				if (item.ResolvesInsertText) {
					CompleteResolvedAsync(context.Editor, context.StartOffset, context.Length).FireAndForget();
					return;
				}
				context.Editor.Document.Replace(context.StartOffset, context.Length, item.InsertText);
				context.EndOffset = context.StartOffset + item.InsertText.Length;
				if (item.CaretOffset is int caret)
					context.Editor.Caret.Offset = context.StartOffset + caret;
			}

			async Task CompleteResolvedAsync(ITextEditor editor, int start, int length)
			{
				try {
					// The range follows edits made meanwhile; a character that chose the item is typed behind it.
					IDocument document = editor.Document;
					ITextAnchor from = document.CreateAnchor(start);
					from.MovementType = AnchorMovementType.BeforeInsertion;
					ITextAnchor to = document.CreateAnchor(start + length);
					to.MovementType = AnchorMovementType.BeforeInsertion;
					string text = await InsertTextFactory(source, listId, index, CancellationToken.None);
					if (text != null && editor.Document == document && !from.IsDeleted && !to.IsDeleted)
						document.Replace(from.Offset, to.Offset - from.Offset, text);
				} catch (Exception ex) {
					LoggingService.Warn("The completion source " + source.FullName + " failed to complete '" + item.DisplayText + "'.", ex);
				}
			}
		}
	}
}
