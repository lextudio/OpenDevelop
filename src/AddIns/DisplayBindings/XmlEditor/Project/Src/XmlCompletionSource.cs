using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.XmlEditor
{
	/// <summary>Completes elements, attributes and attribute values from the schemas of an XML document.</summary>
	[Contribution]
	public sealed class XmlCompletionSource : CompletionSource
	{
		public override CompletionSourceConfiguration CompletionSourceConfiguration => new() {
			AppliesTo = XmlEditorExtension.XmlAndXamlFiles.Select(extension => DocumentFilter.FromGlobPattern("*" + extension)).ToArray(),
			TriggerCharacters = "<",
			TriggersOnWords = true,
		};

		public override async Task<CompletionList> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
		{
			string identifier = XmlParser.GetXmlIdentifierBeforeIndex(new StringTextSource(request.Document.Text), request.Position);
			// While typing, only the start of a name asks: the list is open after that.
			if (request.TypedCharacter != null && identifier.Length > 1)
				return null;
			// The schemas belong to the main thread.
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			return GetCompletions(XmlEditorService.XmlSchemaFileAssociations, request.Document, request.Position, identifier);
		}

		/// <summary>The completions at <paramref name="position"/>, behind the started name <paramref name="identifier"/>; null for none.</summary>
		public static CompletionList GetCompletions(XmlSchemaFileAssociations associations, TextDocumentSnapshot document, int position, string identifier)
		{
			string text = document.Text;
			int elementStart = XmlParser.GetActiveElementStartIndex(text, position);
			if (elementStart < 0 || string.CompareOrdinal(text, elementStart, "<!", 0, 2) == 0 || string.CompareOrdinal(text, elementStart, "<?", 0, 2) == 0)
				return null;
			XmlCompletionItemCollection items = GetItems(associations.Schemas, text.Substring(0, position), associations.GetSchemaCompletion(document.FilePath));
			if (!items.HasItems)
				return null;
			items.Sort();
			return new CompletionList(items.Select(ToItem).ToList()) {
				ApplicableTo = new TextRange(position - identifier.Length, identifier.Length),
				WordCharacters = ":.",
			};
		}

		static XmlCompletionItemCollection GetItems(XmlSchemaCompletionCollection schemas, string textUpToCursor, XmlSchemaCompletion defaultSchema)
		{
			XmlCompletionItemCollection items;
			if (XmlParser.IsInsideAttributeValue(textUpToCursor, textUpToCursor.Length)) {
				items = schemas.GetNamespaceCompletion(textUpToCursor);
				if (items.Count == 0)
					items = schemas.GetAttributeValueCompletion(textUpToCursor, textUpToCursor.Length, defaultSchema);
			} else {
				items = schemas.GetAttributeCompletion(textUpToCursor, defaultSchema);
				if (items.Count == 0)
					items = schemas.GetElementCompletion(textUpToCursor, defaultSchema);
			}
			return items;
		}

		// An attribute comes with its quotes, and the caret goes between them.
		static CompletionItem ToItem(XmlCompletionItem item) => item.DataType == XmlCompletionItemType.XmlAttribute
			? new CompletionItem(item.Text) { InsertText = item.Text + "=\"\"", CaretOffset = item.Text.Length + 2, Description = item.Description }
			: new CompletionItem(item.Text) { Description = item.Description };
	}
}
