using System;
using System.Linq;
using System.Reflection;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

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

	/// <summary>Editors differ in this: Tab takes the rest of the word away when the server offers it, Enter leaves it.</summary>
	[UITheory]
	[InlineData('\t', "WriteLine")]
	[InlineData('\0', "WriteLineLine")]
	public void TabReplacesTheWholeWord(char key, string expected)
	{
		var document = new TextDocument("WriLine");
		TextSpan To(int column) => new(new TextPosition(1, 1), new TextPosition(1, column));
		var item = new CompletionItem("WriteLine") { FilterText = "WriteLine", ReplacementSpan = To(4), TabReplacementSpan = To(8), CommitCharacters = "(" };
		var list = LanguageServiceCompletionItemList.FromResult(new CompletionResult([item], To(4)) { CommitCharacters = "." }, document, 3);
		var editor = DispatchProxy.Create<ITextEditor, CompletionLateAnswerTests.EditorOver>();
		((CompletionLateAnswerTests.EditorOver)(object)editor).Document = document;
		list.Complete(new CompletionContext { Editor = editor, StartOffset = 0, EndOffset = 3, CompletionChar = key }, list.Items.Single());
		Assert.Equal(expected, document.Text);
		var details = (ICompletionItemDetails)list.Items.Single();
		Assert.Equal((true, false), (details.IsCommitCharacter('('), details.IsCommitCharacter('.')));
	}

	[UITheory]
	[InlineData("background", '-', false, CompletionItemListKeyResult.NormalKey)]
	[InlineData("color", '-', false, CompletionItemListKeyResult.InsertionKey)]
	[InlineData("color", ' ', true, CompletionItemListKeyResult.Cancel)] // x => ...
	[InlineData("color", ' ', false, CompletionItemListKeyResult.InsertionKey)]
	public void AKeyGoesOnWithTheWordOrTakesAnEntry(string word, char key, bool isSuggestion, CompletionItemListKeyResult expected)
	{
		var items = new[] { "background-color", "color" }.Select(name => new CompletionItem(name) { FilterText = name }).ToArray();
		var list = LanguageServiceCompletionItemList.FromResult(new CompletionResult(items, null) { IsSuggestion = isSuggestion }, new TextDocument(word), word.Length);
		Assert.Equal(expected, list.ProcessInput(key));
	}

	/// <summary>"If a > 3 " must not become "If a > Int32 "; a list of numbers goes on with them.</summary>
	[UITheory]
	[InlineData("", '3', CompletionItemListKeyResult.Cancel, "Int32", "Double")]
	[InlineData("Int", '3', CompletionItemListKeyResult.NormalKey, "Int32", "Double")]
	[InlineData("", '3', CompletionItemListKeyResult.NormalKey, "31", "42")]
	public void ANumberTakesNoEntry(string word, char key, CompletionItemListKeyResult expected, params string[] names)
	{
		var items = names.Select(name => new CompletionItem(name) { FilterText = name }).ToArray();
		var list = LanguageServiceCompletionItemList.FromResult(new CompletionResult(items, null), new TextDocument("a > " + word), 4 + word.Length);
		Assert.Equal(expected, list.ProcessInput(key));
	}

	/// <summary>"let f x = " must not become "let f x =abs ", nor "match x with" and Enter "match x withNull".</summary>
	[UITheory]
	[InlineData("abs", "", false, true, false, true, true)]
	[InlineData("abs", "", false, false, false, true, false)] // Ctrl+Space, then Enter
	[InlineData("abs", "", true, true, false, false, false)] // recommended by the service
	[InlineData("abs", "", false, true, true, false, false)] // the user moved to it
	[InlineData("abs", "ab", false, true, false, false, false)]
	[InlineData("abs", "abs", false, true, false, false, true)]
	public void AnItemNobodyChoseIsLeftAlone(string name, string typed, bool isPreselected, bool isOpenedByTyping, bool isChosen, bool byKey, bool byEnter)
	{
		var item = new CompletionItem(name) { FilterText = name, Preselect = isPreselected };
		var list = LanguageServiceCompletionItemList.FromResult(new CompletionResult([item], null) { EnterLeavesFullWord = true }, new TextDocument(typed), typed.Length);
		list.IsOpenedByTyping = isOpenedByTyping;
		Assert.Equal((byKey, byEnter), (list.LeavesItem(list.Items.Single(), typed, isChosen, false), list.LeavesItem(list.Items.Single(), typed, isChosen, true)));
	}

	/// <summary>"If a > 3 Then" and Enter: Visual Basic takes the word and goes to the next line.</summary>
	[UITheory]
	[InlineData("Then", null, false, true, true)]
	[InlineData("Then", null, false, false, false)] // C#
	[InlineData("Sub $0\nEnd Sub", null, true, true, false)]
	[InlineData("Sub A()\n\t\nEnd Sub", 9, false, true, false)] // an override with its body
	public void EnterMakesANewLineWhereTheLanguageWantsIt(string inserted, int? caret, bool isSnippet, bool byLanguage, bool expected)
	{
		var item = new CompletionItem("Then", inserted) { FilterText = "Then", CaretOffset = caret, IsSnippet = isSnippet };
		var result = new CompletionResult([item], null) { EnterMakesNewLine = byLanguage };
		var list = LanguageServiceCompletionItemList.FromResult(result, new TextDocument("then"), 4);
		Assert.Equal(expected, list.MakesNewLine(list.Items.Single()));
		// In the debugger's console Enter evaluates
		var other = LanguageServiceCompletionItemList.ForOtherDocument(result, null!);
		Assert.False(other.MakesNewLine(other.Items.Single()));
	}

	[Theory]
	[InlineData("1.", false)]
	[InlineData("10L", false)]
	[InlineData("0xF", false)]
	[InlineData("x1.", true)]
	[InlineData("List.", true)]
	[InlineData("a", true)]
	[InlineData("=", true)]
	public void ANumberOpensNoList(string text, bool expected)
	{
		var method = typeof(LspCodeCompletionBinding).GetMethod("CanOpenAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
		Assert.Equal(expected, method.Invoke(new LspCodeCompletionBinding(), [new TextDocument(text), text.Length]));
	}

	[Theory]
	[InlineData("source.fsharp string.quoted.double.fsharp", true)]
	[InlineData("source.cs comment.line.double-slash.cs", true)]
	[InlineData("source.cs comment.block.documentation.cs", true)]
	[InlineData("source.cs comment.block.documentation.cs string.quoted.double.cs", false)]
	[InlineData("source.vbnet comment.block.documentation.vb", true)]
	[InlineData("source.vbnet comment.block.documentation.vb string.quoted.double.vb", false)]
	[InlineData("source.cs", false)]
	[InlineData("", false)]
	[InlineData("source.cs string.quoted.double.cs meta.interpolation.cs", false)]
	[InlineData("source.cs string.quoted.double.cs meta.interpolation.cs string.quoted.double.cs", true)]
	[InlineData("source.css string.quoted.double.css", false)]
	[InlineData("source.json string.quoted.double.json", false)]
	[InlineData("text.xml string.quoted.double.xml", false)]
	[InlineData("text.html.basic comment.block.html", true)]
	public void WordsInStringsAndCommentsAreNoNames(string scopes, bool expected)
	{
		var type = System.Reflection.Assembly.Load("ICSharpCode.AvalonEdit.AddIn").GetType("ICSharpCode.AvalonEdit.AddIn.TextMateTextKinds", throwOnError: true)!;
		var method = type.GetMethod("IsPlainText", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.Equal(expected, method.Invoke(null, [scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)]));
	}

	/// <summary>Brackets are matched apart in these, also where a string is a value and so gets completion.</summary>
	[Theory]
	[InlineData("source.json string.quoted.double.json", true)]
	[InlineData("source.cs comment.block.documentation.cs string.quoted.double.cs", true)]
	[InlineData("source.cs string.quoted.double.cs meta.interpolation.cs", false)]
	[InlineData("source.cs", false)]
	[InlineData("", null)]
	public void StringsAndCommentsOfEveryLanguage(string scopes, bool? expected)
	{
		var type = System.Reflection.Assembly.Load("ICSharpCode.AvalonEdit.AddIn").GetType("ICSharpCode.AvalonEdit.AddIn.TextMateTextKinds", throwOnError: true)!;
		var method = type.GetMethod("IsStringOrComment", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.Equal(expected, method.Invoke(null, [scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)]));
	}

	/// <summary>An unknown language would leave its files without colors and only write a line to the log.</summary>
	[Fact]
	public void TheCommonFilesHaveTheirGrammars()
	{
		var assembly = System.Reflection.Assembly.Load("ICSharpCode.AvalonEdit.AddIn");
		ICSharpCode.AvalonEdit.AddIn.TextMateGrammarRegistration[] Get(string name) => (ICSharpCode.AvalonEdit.AddIn.TextMateGrammarRegistration[])assembly
			.GetType("ICSharpCode.AvalonEdit.AddIn.TextMateGrammarRegistrations", throwOnError: true)!.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
		var common = Get("Common");
		var options = new TextMateSharp.Grammars.RegistryOptions(TextMateSharp.Grammars.ThemeName.LightPlus);
		var registry = new TextMateSharp.Registry.Registry(options);

		Assert.Contains(common, registration => registration.HandlesExtension(".json"));
		Assert.All(common, registration => Assert.NotNull(registry.LoadGrammar(options.GetScopeByLanguageId(registration.LanguageId))));
		var extensions = common.Concat(Get("Own")).Where(registration => !registration.Id.Contains(".IntegrationFixture")).SelectMany(registration => registration.Extensions).ToArray();
		Assert.Equal(extensions.Distinct(StringComparer.OrdinalIgnoreCase), extensions);
	}

	/// <summary>The grammar of TextMateSharp names only the end of a comment. XSL takes the rules of XML.</summary>
	[Theory]
	[InlineData("text.xml.opendevelop")]
	[InlineData("text.xml.xsl.opendevelop")]
	public void TheTextOfAnXmlCommentIsAComment(string scope)
	{
		var assembly = System.Reflection.Assembly.Load("ICSharpCode.AvalonEdit.AddIn");
		var options = new TextMateSharp.Grammars.RegistryOptions(TextMateSharp.Grammars.ThemeName.LightPlus);
		options.LoadFromLocalFile("Xml", System.IO.Path.Combine(System.IO.Path.GetDirectoryName(assembly.Location)!, "Resources", "TextMate", "Xml", "package.json"));
		var grammar = new TextMateSharp.Registry.Registry(options).LoadGrammar(scope);

		var first = grammar.TokenizeLine("<a b=\"c\"/> <!-- one");
		var second = grammar.TokenizeLine("two --> <d/>", first.RuleStack, TimeSpan.MaxValue);

		bool IsComment(TextMateSharp.Grammars.ITokenizeLineResult line, int column)
			=> line.Tokens.Single(token => token.StartIndex <= column && column < token.EndIndex).Scopes.Contains("comment.block.xml");
		Assert.False(IsComment(first, 1));
		Assert.True(IsComment(first, 11));
		Assert.True(IsComment(first, 17));
		Assert.True(IsComment(second, 0));
		Assert.False(IsComment(second, 9));
	}

	/// <summary>TextMateSharp has a VBScript/ASP grammar for the same language id.</summary>
	[Theory]
	[InlineData("VB", "vb", "source.vbnet")]
	[InlineData("T4", "t4", "source.t4")]
	public void APackagesOwnGrammarComesFirst(string folder, string language, string scope)
	{
		var assembly = System.Reflection.Assembly.Load("ICSharpCode.AvalonEdit.AddIn");
		var registration = new ICSharpCode.AvalonEdit.AddIn.TextMateGrammarRegistration(folder,
			System.IO.Path.Combine(System.IO.Path.GetDirectoryName(assembly.Location)!, "Resources", "TextMate", folder), language, [".x"]);
		var method = assembly.GetType("ICSharpCode.AvalonEdit.AddIn.TextMateGrammarService", throwOnError: true)!.GetMethod("GetPackageScope", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.Equal(scope, method.Invoke(null, [registration]));
	}
}
