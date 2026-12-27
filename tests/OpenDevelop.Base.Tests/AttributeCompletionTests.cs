using System;
using System.Linq;
using System.Reflection;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.LanguageServices;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Typing an attribute key by key while the list offers it with its quotes, as the XAML language server does.</summary>
public class AttributeCompletionTests
{
	const string Tag = "<Button ";

	public AttributeCompletionTests() => SD.InitializeForUnitTests(); // the keys that take an entry are a setting

	static (TextDocument Document, ICompletionItemList List) Open(string word, params string[] names)
	{
		var document = new TextDocument(Tag + word + "\n</Page>");
		var span = new TextSpan(new TextPosition(1, Tag.Length + 1), new TextPosition(1, Tag.Length + word.Length + 1));
		var items = names.Select(name => new CompletionItem(name, name + "=\"$0\"") {
			FilterText = name, SortText = name, IsSnippet = true, ReplacementSpan = span
		}).ToArray();
		return (document, LanguageServiceCompletionItemList.FromResult(new CompletionResult(items, span), document, Tag.Length + word.Length));
	}

	static string Complete(string word, char key)
	{
		var (document, list) = Open(word, "Content");
		var editor = DispatchProxy.Create<ITextEditor, CompletionLateAnswerTests.EditorOver>();
		((CompletionLateAnswerTests.EditorOver)(object)editor).Document = document;
		var context = new CompletionContext { Editor = editor, StartOffset = Tag.Length, EndOffset = Tag.Length + word.Length, CompletionChar = key };
		list.Complete(context, list.Items.Single());
		Assert.False(context.CompletionCharHandled);
		return document.GetText(Tag.Length, context.EndOffset - Tag.Length);
	}

	[UITheory]
	[InlineData('=', "Content")]
	[InlineData(' ', "Content")]
	[InlineData('\t', "Content=\"\"")]
	[InlineData('\0', "Content=\"\"")] // Enter and the mouse
	public void OnlyWhoDoesNotTypeTheQuotesGetsThem(char key, string expected)
	{
		Assert.Equal(expected, Complete("Con", key));
		Assert.Equal(expected, Complete("Content", key));
	}

	[UITheory]
	[InlineData("Canvas", '.', CompletionItemListKeyResult.NormalKey)]
	[InlineData("x", ':', CompletionItemListKeyResult.NormalKey)]
	[InlineData("Grid", '.', CompletionItemListKeyResult.Cancel)]
	[InlineData("Con", '=', CompletionItemListKeyResult.InsertionKey)]
	[InlineData("Con", 't', CompletionItemListKeyResult.NormalKey)]
	[InlineData("", '>', CompletionItemListKeyResult.Cancel)]
	[InlineData("", '/', CompletionItemListKeyResult.Cancel)]
	public void ADotAndAColonBelongToTheName(string word, char key, CompletionItemListKeyResult expected)
		=> Assert.Equal(expected, Open(word, "Canvas.Bottom", "Canvas.Left", "Content", "x:Name").List.ProcessInput(key));

	[UIFact]
	public void AnotherLanguageTakesTheEntryWithADot()
	{
		var document = new TextDocument("Con");
		var span = new TextSpan(new TextPosition(1, 1), new TextPosition(1, 4));
		var list = LanguageServiceCompletionItemList.FromResult(
			new CompletionResult([new CompletionItem("Console") { FilterText = "Console", SortText = "Console" }], span), document, 3);
		Assert.Equal(CompletionItemListKeyResult.InsertionKey, list.ProcessInput('.'));
	}
}
