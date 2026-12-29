using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Controls;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.LanguageServices;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Accepting a completion whose full text the service still has to tell: it must not wait for the answer.</summary>
public class CompletionLateAnswerTests
{
	const string Before = "class A {\n\toverride Eq";
	readonly TextDocument document = new(Before + "\n}\n");
	readonly TaskCompletionSource<CompletionItem> answer = new();
	readonly ITextEditor editor;
	readonly CaretAt caret;

	public CompletionLateAnswerTests()
	{
		ITextEditorCaret caretProxy = DispatchProxy.Create<ITextEditorCaret, CaretAt>();
		caret = (CaretAt)(object)caretProxy;
		caret.Document = document;
		editor = DispatchProxy.Create<ITextEditor, EditorOver>();
		((EditorOver)(object)editor).Document = document;
		((EditorOver)(object)editor).Caret = caretProxy;
	}

	static CompletionItem Plain => new("Equals") { ResolveId = "1" };
	static CompletionItem Whole => new("Equals", "public override bool Equals(object o)\n\t{\n\t}") {
		ReplacementSpan = new TextSpan(new TextPosition(2, 2), new TextPosition(2, 13)),
		AdditionalEdits = [new TextEdit(new TextSpan(new TextPosition(1, 1), new TextPosition(1, 1)), "using System;\n")],
		CaretOffset = 6
	};
	const string WholeText = "using System;\nclass A {\n\tpublic override bool Equals(object o)\n\t{\n\t}";

	ICompletionItem Item(CompletionItem plain)
	{
		var features = DispatchProxy.Create<ILanguageServerFeatures, Answer>();
		((Answer)(object)features).Task = answer.Task;
		return (ICompletionItem)Activator.CreateInstance(typeof(ITextEditor).Assembly
			.GetType("ICSharpCode.SharpDevelop.LanguageServices.LanguageServerCompletionItem", throwOnError: true)!, plain, features)!;
	}

	void Accept(CompletionItem? plain = null)
	{
		int end = document.Text.IndexOf("Eq", StringComparison.Ordinal) + 2;
		var context = new CompletionContext { Editor = editor, StartOffset = end - 2, EndOffset = end };
		Item(plain ?? Plain).Complete(context);
		caret.Offset = context.EndOffset;
	}

	void Type(string text)
	{
		int at = caret.Offset;
		document.Insert(at, text);
		caret.Offset = at + text.Length;
	}

	[UIFact]
	public async Task ThePlainTextComesAtOnceAndTheWholeWhenItIsKnown()
	{
		Accept();
		Assert.Equal("class A {\n\toverride Equals\n}\n", document.Text);

		await AnswerAsync();
		Assert.Equal(WholeText + "\n}\n", document.Text);
		Assert.Equal(WholeText.IndexOf("public", StringComparison.Ordinal) + 6, caret.Offset);
	}

	[UIFact]
	public async Task WhatWasTypedBehindItStays()
	{
		Accept();
		Type(";");
		await AnswerAsync();
		Assert.Equal(WholeText + ";\n}\n", document.Text);
	}

	[UIFact]
	public async Task AWordThatWasChangedIsLeftAlone()
	{
		Accept();
		Type("Not");
		string typed = document.Text;
		await AnswerAsync();
		Assert.Equal(typed, document.Text);
	}

	/// <summary>Whoever goes on with a space or = after "see" types the attribute and its quotes too.</summary>
	[UITheory]
	[InlineData(' ', false, "/// <see")]
	[InlineData(' ', true, "/// <see")]
	[InlineData('\t', false, "/// <see cref=\"\"/>")]
	[InlineData('\t', true, "/// <see cref=\"\"/>")]
	public async Task TheQuotesOfADocumentationCommentAreNotWrittenForATypedKey(char key, bool isKnown, string expected)
	{
		document.Text = "/// <se";
		var item = Item(new CompletionItem("see") { ResolveId = "1" });
		var whole = new CompletionItem("see", "<see cref=\"\"/>") {
			ReplacementSpan = new TextSpan(new TextPosition(1, 5), new TextPosition(1, 8)), CaretOffset = 11
		};
		if (isKnown) {
			_ = ((IFancyCompletionItem)item).Description; // selecting it asks for the rest
			await AnswerAsync(whole);
		}
		caret.Offset = document.TextLength;
		var context = new CompletionContext { Editor = editor, StartOffset = 5, EndOffset = 7, CompletionChar = key };
		item.Complete(context);
		if (!isKnown) {
			caret.Offset = context.EndOffset;
			await AnswerAsync(whole);
		}

		Assert.Equal(expected, document.Text);
	}

	static CompletionItem Call => new("Equals", "Equals(${1:other})$0;") { IsSnippet = true };

	[UITheory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ASnippetIsWrittenAsItsTextAndNotAsItsSource(bool inTextArea)
	{
		if (inTextArea)
			((EditorOver)(object)editor).TextArea = new TextArea { Document = document };
		Accept();
		if (inTextArea)
			((EditorOver)(object)editor).TextArea!.Caret.Offset = caret.Offset;
		await AnswerAsync(Call);
		Assert.Equal("class A {\n\toverride Equals(other);\n}\n", document.Text);
		// The editor starts at the first tab stop, as it does for a snippet that is known at once.
		if (inTextArea)
			Assert.Equal("other", ((EditorOver)(object)editor).TextArea!.Selection.GetText());
	}

	[UIFact]
	public async Task ASnippetLeavesTheCaretToTheUserWhoTypesOn()
	{
		var area = new TextArea { Document = document };
		((EditorOver)(object)editor).TextArea = area;
		Accept();
		Type(" + 1");
		area.Caret.Offset = caret.Offset;
		await AnswerAsync(Call);
		Assert.Equal("class A {\n\toverride Equals(other); + 1\n}\n", document.Text);
		Assert.Equal(document.Text.IndexOf(" + 1", StringComparison.Ordinal) + 4, area.Caret.Offset);
	}

	/// <summary>The debugger's console asks about the source file of the frame, whose ranges and edits mean nothing in the console.</summary>
	[UIFact]
	public async Task AnItemOfAnotherDocumentDescribesItselfAndInsertsItsPlainText()
	{
		var features = DispatchProxy.Create<ILanguageServerFeatures, Answer>();
		((Answer)(object)features).Task = answer.Task;
		var plain = new CompletionItem("Equals") { FilterText = "Equals", SortText = "Equals", ResolveId = "1" };
		var item = LanguageServiceCompletionItemList.ForOtherDocument(new CompletionResult([plain], null), features).Items.Single();
		var tooltip = Assert.IsType<ContentControl>(((IFancyCompletionItem)item).Description);
		Assert.Equal("Equals", Assert.IsType<TextBlock>(tooltip.Content).Text);

		await AnswerAsync(new CompletionItem("Equals", Whole.InsertionText, "bool object.Equals(object o)") {
			ReplacementSpan = Whole.ReplacementSpan, AdditionalEdits = Whole.AdditionalEdits, CaretOffset = Whole.CaretOffset
		});
		Assert.Equal("bool object.Equals(object o)", Assert.IsType<TextBlock>(Assert.Single(Assert.IsType<StackPanel>(tooltip.Content).Children.Cast<object>())).Text);

		int end = Before.Length;
		var context = new CompletionContext { Editor = editor, StartOffset = end - 2, EndOffset = end };
		item.Complete(context);
		Assert.Equal("class A {\n\toverride Equals\n}\n", document.Text);
		Assert.Equal(end + 4, context.EndOffset);
	}

	/// <summary>A blank line at the top of blank lines: the text in front of the word looks as it did before the edit.</summary>
	[UIFact]
	public async Task AnEditThatCannotBeSeenInFrontOfTheWordIsAppliedOnce()
	{
		document.Text = "\n\nEq";
		Accept(new CompletionItem("Equals") { ResolveId = "1", ResolveData = "data" });
		await AnswerAsync(new CompletionItem("Equals") {
			AdditionalEdits = [new TextEdit(new TextSpan(new TextPosition(1, 1), new TextPosition(1, 1)), "\n")]
		});
		Assert.Equal("\n\n\nEquals", document.Text);
	}

	async Task AnswerAsync(CompletionItem? whole = null)
	{
		answer.SetResult(whole ?? Whole);
		await Task.Delay(100, TestContext.Current.CancellationToken);
	}

	public class Answer : DispatchProxy
	{
		public Task<CompletionItem> Task = null!;
		protected override object? Invoke(MethodInfo? method, object?[]? arguments)
			=> method!.Name == "ResolveCompletionAsync" ? Task : throw new NotSupportedException(method.Name);
	}

	public class EditorOver : DispatchProxy
	{
		public IDocument Document = null!;
		public ITextEditorCaret Caret = null!;
		public TextArea? TextArea;
		protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method!.Name switch {
			"get_Document" => Document,
			"get_Caret" => Caret,
			"GetService" => TextArea,
			_ => null
		};
	}

	/// <summary>A caret that moves with the text, as the editor's does.</summary>
	public class CaretAt : DispatchProxy
	{
		ITextAnchor anchor = null!;
		public TextDocument Document = null!;
		public int Offset {
			get => anchor.Offset;
			set {
				anchor = Document.CreateAnchor(value);
				anchor.MovementType = AnchorMovementType.AfterInsertion;
				anchor.SurviveDeletion = true;
			}
		}
		protected override object? Invoke(MethodInfo? method, object?[]? arguments)
		{
			if (method!.Name == "set_Offset")
				Offset = (int)arguments![0]!;
			return method.Name == "get_Offset" ? Offset : null;
		}
	}
}
