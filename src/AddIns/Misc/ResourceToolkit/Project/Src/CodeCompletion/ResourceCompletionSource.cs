using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Hornung.ResourceToolkit.Gui;
using Hornung.ResourceToolkit.Refactoring;
using Hornung.ResourceToolkit.Resolver;
using Hornung.ResourceToolkit.ResourceFileContent;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace Hornung.ResourceToolkit.CodeCompletion
{
    /// <summary>Completes resource keys: after "${res:" in any file, and in the string literals that name a key in C#.</summary>
    [Contribution]
    public sealed class ResourceCompletionSource : CompletionSource
    {
        const string Icon = "Icons.16x16.Literal";

        public override CompletionSourceConfiguration CompletionSourceConfiguration => new() { TriggerCharacters = ":\"" };

        public override async Task<CompletionList> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
        {
            string fileName = request.Document.FilePath, text = request.Document.Text;
            bool isTag = request.TypedCharacter == ':';
            if (isTag
                ? !text.AsSpan(0, request.Position).EndsWith(ICSharpCodeCoreResourceResolver.ResourceReferenceToken)
                : request.TypedCharacter != '"' || !fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }
            // The projects, and the cached resource files, belong to the main thread.
            await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            ResourceResolveResult result = ResourceResolverService.Resolve(fileName, text, request.Position, request.TypedCharacter);
            IResourceFileContent content = result?.ResourceFileContent;
            if (content == null) {
                return null;
            }
            if (result.ResourceSetReference.ResourceSetName == ICSharpCodeCoreResourceResolver.ICSharpCodeCoreLocalResourceSetName) {
                IResourceFileContent hostContent = ICSharpCodeCoreResourceResolver.GetICSharpCodeCoreHostResourceSet(fileName).ResourceFileContent;
                if (hostContent != null) {
                    content = new MergedResourceFileContent(content, new IResourceFileContent[] { hostContent });
                }
            }

            // The key's end, unless the text has it already.
            char? next = request.Position < text.Length ? text[request.Position] : null;
            string suffix = next == (isTag ? '}' : '"') ? "" : isTag ? "}" : "\"";
            var items = new List<CompletionItem>();
            foreach (KeyValuePair<string, object> entry in content.Data) {
                items.Add(new CompletionItem(entry.Key) {
                    InsertText = InsertTextOf(entry.Key, isTag, suffix),
                    Description = ResourceResolverService.FormatResourceDescription(content, entry.Key),
                    Image = Icon,
                });
            }
            items.Add(new NewResourceItem(content, key => InsertTextOf(key, isTag, suffix)));
            return new CompletionList(items) { WordCharacters = "." };
        }

        static string InsertTextOf(string key, bool isTag, string suffix)
        {
            // In C# the key is escaped, without the literal's quotes: the first one was typed.
            return (isTag ? key : RoslynAstCacheService.GenerateKeyLiteral(key)[1..^1]) + suffix;
        }

        public override async Task<string> GetInsertTextAsync(CompletionItem item, CancellationToken cancellationToken)
        {
            if (item is not NewResourceItem newItem) {
                return await base.GetInsertTextAsync(item, cancellationToken);
            }
            await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            return newItem.AskForKey();
        }

        /// <summary>Asks for a new key and its value, adds them to the resource file and inserts the key.</summary>
        sealed class NewResourceItem : CompletionItem
        {
            readonly IResourceFileContent content;
            readonly Func<string, string> insertTextOf;

            public NewResourceItem(IResourceFileContent content, Func<string, string> insertTextOf)
                : base(StringParser.Parse("${res:Hornung.ResourceToolkit.CodeCompletion.AddNewEntry}"))
            {
                this.content = content;
                this.insertTextOf = insertTextOf;
                this.Description = String.Format(CultureInfo.CurrentCulture, StringParser.Parse("${res:Hornung.ResourceToolkit.CodeCompletion.AddNewDescription}"), content.FileName);
                this.Image = Icon;
                this.ResolvesInsertText = true;
            }

            public string AskForKey()
            {
                var dialog = new EditStringResourceDialog(content, null, null, true) { Owner = SD.Workbench.MainWindow };
                if (dialog.ShowDialog() != true) {
                    return null;
                }
                return ResourceRefactoringService.TryChange(content, () => content.Add(dialog.Key, dialog.Value)) ? insertTextOf(dialog.Key) : null;
            }
        }
    }
}
