using System;
using System.Linq;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
    public sealed class LanguageServiceCompletionItemList : DefaultCompletionItemList
    {
        public static LanguageServiceCompletionItemList FromResult(CompletionResult result, ILanguageServerFeatures features = null)
        {
            if (result is null)
                throw new ArgumentNullException(nameof(result));

            var list = new LanguageServiceCompletionItemList();
            // Items with a filter text (a language server's, Roslyn's) come with their own order.
            if (result.Items.Count > 0 && result.Items[0].FilterText != null)
            {
                list.Items.AddRange(result.Items.OrderBy(item => item.SortText, StringComparer.Ordinal).Select(item => new LanguageServerCompletionItem(item, features)));
                list.SuggestedItem = list.Items.Cast<LanguageServerCompletionItem>().FirstOrDefault(item => item.IsPreselected) ?? list.Items.FirstOrDefault();
            }
            else
            {
                list.Items.AddRange(result.Items.Select(ConvertItem));
                list.SortItems();
                list.SuggestedItem = list.Items.FirstOrDefault();
            }
            list.IsIncomplete = result.IsIncomplete;
            list.isSuggestion = result.IsSuggestion;
            list.enterLeavesFullWord = result.EnterLeavesFullWord;
            list.enterMakesNewLine = result.EnterMakesNewLine;
            foreach (var item in list.Items.OfType<LanguageServerCompletionItem>())
                item.ListCommitCharacters = result.CommitCharacters;
            return list;
        }

        /// <summary>
        /// The list for an editor whose text is not the document the service was asked about (an expression in the debugger's
        /// console). Its items describe themselves when selected, but insert their plain text: the range and the edits of a
        /// whole item belong to that other document.
        /// </summary>
        public static LanguageServiceCompletionItemList ForOtherDocument(CompletionResult result, ILanguageServerFeatures features)
        {
            var list = FromResult(result, features);
            list.enterMakesNewLine = false; // Enter evaluates the expression
            foreach (var item in list.Items.OfType<LanguageServerCompletionItem>())
                item.InsertsPlainText = true;
            return list;
        }

        /// <summary>The service has more items for a longer word; see <see cref="CompletionResult.IsIncomplete"/>.</summary>
        public bool IsIncomplete { get; private set; }

        /// <summary>
        /// The list for a window opened at <paramref name="caretOffset"/>: the word already typed (the result's
        /// replacement span, else the identifier characters before the caret) becomes the preselection, so the window
        /// starts at the word, filters by it and highlights the matching item instead of showing every item from the
        /// caret with the first one selected.
        /// </summary>
        public static LanguageServiceCompletionItemList FromResult(CompletionResult result, IDocument document, int caretOffset, ILanguageServerFeatures features = null)
        {
            var list = FromResult(result, features);
            if (document is null)
                return list;
            caretOffset = Math.Max(0, Math.Min(caretOffset, document.TextLength));
            int start = caretOffset;
            int end = caretOffset;
            if (result.ReplacementSpan is TextSpan span) {
                start = Math.Max(0, Math.Min(document.GetOffset(span.Start.Line, span.Start.Column), caretOffset));
                end = Math.Max(caretOffset, Math.Min(document.GetOffset(span.End.Line, span.End.Column), document.TextLength));
            } else {
                while (start > 0 && IsWordCharacter(document.GetCharAt(start - 1)))
                    start--;
            }
            list.document = document;
            list.wordStart = start;
            list.PreselectionLength = caretOffset - start;
            list.PostselectionLength = end - caretOffset;
            foreach (var item in list.Items.OfType<LanguageServerCompletionItem>())
                item.SetRequest(document, caretOffset, list.PostselectionLength);
            if (list.PreselectionLength > 0)
                list.SuggestedItem = null; // the window selects the best match for the typed word
            return list;
        }

        IDocument document;
        int wordStart;
        string[] attributeNames;
        bool isSuggestion;
        bool enterLeavesFullWord;
        bool enterMakesNewLine;

        /// <summary>Whether Enter, which takes <paramref name="item"/>, also makes a new line.</summary>
        public bool MakesNewLine(ICompletionItem item)
            => enterMakesNewLine && item is LanguageServerCompletionItem { IsPlainWord: true };

        /// <summary>The list came by itself while the user was typing, not by Ctrl+Space.</summary>
        public bool IsOpenedByTyping { get; set; }

        /// <summary>
        /// Whether a key that would take <paramref name="item"/> only types itself. As long as no letter is typed the item is
        /// just the first of the list, not one the user means ("let f x = " must not become "let f x =abs "), unless the
        /// service recommends it or the user moved to it. Tab always takes it, and Enter in a list the user asked for.
        /// </summary>
        public bool LeavesItem(ICompletionItem item, string typedWord, bool isChosen, bool isEnter)
        {
            if (isChosen)
                return false;
            if (string.IsNullOrEmpty(typedWord))
                return (item as LanguageServerCompletionItem)?.IsPreselected != true && (!isEnter || IsOpenedByTyping);
            return isEnter && enterLeavesFullWord && (item as LanguageServerCompletionItem)?.IsJust(typedWord) == true;
        }

        /// <summary>
        /// A key in the name of an attribute: the dot of Canvas.Left and the colon of x:Name belong to the name and take no
        /// entry, and without a typed word no key but a letter does, so that the end of a tag can be typed.
        /// </summary>
        public override CompletionItemListKeyResult ProcessInput(char key)
        {
            // background-color: the hyphen goes on with the word.
            if (key == '-' && document != null && TypedWord() is { Length: > 0 } word
                && Items.Any(item => item.Text.StartsWith(word + key, StringComparison.OrdinalIgnoreCase)))
                return CompletionItemListKeyResult.NormalKey;
            // A number: "If a > 3" must not find Int32 by its digit, for the next space to take it.
            if (char.IsDigit(key) && document != null && TypedWord().Length == 0 && !Items.Any(item => item.Text.StartsWith(key)))
                return CompletionItemListKeyResult.Cancel;
            if (document != null && !IsWordCharacter(key)) {
                attributeNames ??= Items.OfType<LanguageServerCompletionItem>().Where(item => item.AttributeName != null).Select(item => item.Text).ToArray();
                if (attributeNames.Length > 0) {
                    string typed = TypedWord();
                    if (typed.Length == 0)
                        return CompletionItemListKeyResult.Cancel;
                    if (key is '.' or ':') {
                        string longer = typed + key;
                        return attributeNames.Any(name => name.StartsWith(longer, StringComparison.OrdinalIgnoreCase))
                            ? CompletionItemListKeyResult.NormalKey : CompletionItemListKeyResult.Cancel;
                    }
                }
            }
            var result = base.ProcessInput(key);
            return isSuggestion && result == CompletionItemListKeyResult.InsertionKey ? CompletionItemListKeyResult.Cancel : result;
        }

        string TypedWord()
        {
            int end = wordStart;
            while (end < document.TextLength && (IsWordCharacter(document.GetCharAt(end)) || document.GetCharAt(end) is '.' or ':' or '-'))
                end++;
            return document.GetText(wordStart, end - wordStart);
        }

        static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';

        static ICompletionItem ConvertItem(CompletionItem item)
        {
            return new LanguageServiceCompletionItem(item);
        }

        sealed class LanguageServiceCompletionItem : DefaultCompletionItem
        {
            readonly CompletionItem _item;

            IImage _image;
            bool _imageResolved;

            public LanguageServiceCompletionItem(CompletionItem item)
                : base(item.InsertionText)
            {
                _item = item ?? throw new ArgumentNullException(nameof(item));
                Description = item.Description ?? string.Empty;
            }

            // Resolved on first use: a list can hold thousands of items and a window shows a few dozen.
            public override IImage Image {
                get {
                    if (!_imageResolved) {
                        _imageResolved = true;
                        var source = LanguageServiceCompletionImages.GetImage(_item);
                        if (source != null)
                            _image = new ImageSourceOnlyImage(source);
                    }
                    return _image;
                }
                set {
                    _image = value;
                    _imageResolved = true;
                }
            }

            public override string Description { get; set; }

            public override void Complete(CompletionContext context)
            {
                if (context is null)
                    throw new ArgumentNullException(nameof(context));

                context.Editor.Document.Replace(context.StartOffset, context.Length, _item.InsertionText);
                context.EndOffset = context.StartOffset + _item.InsertionText.Length;
            }
        }
    }
}
