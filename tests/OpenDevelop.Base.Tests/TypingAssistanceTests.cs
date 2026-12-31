using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What typing Enter, a brace or a comment adds in C# and Visual Basic. "|" marks the caret, "→" the text after the character.
/// The sources are what the editor holds at that moment: after Enter the new line has the indentation of the line above.</summary>
public sealed class TypingAssistanceTests : IDisposable
{
	static readonly TypingOptions Options = new(InsertBlockEnd: true, UseTabs: false, IndentationSize: 4);
	static CancellationToken Token => TestContext.Current.CancellationToken;
	readonly CSharpVBLanguageService service = new();

	public void Dispose() => service.Dispose();

	static DocumentId NewId(string extension) => new(Path.Combine(Path.GetTempPath(), "Typing-" + Guid.NewGuid().ToString("N") + extension));

	static string Apply(string text, TypingResult result)
	{
		var document = new ICSharpCode.AvalonEdit.Document.TextDocument(text);
		for (int i = result.Edits.Count - 1; i >= 0; i--) {
			var edit = result.Edits[i];
			int start = document.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column);
			document.Replace(start, document.GetOffset(edit.Span.End.Line, edit.Span.End.Column) - start, edit.NewText);
		}
		return result.CaretOffset is { } caret ? document.Text.Insert(caret, "|") : document.Text;
	}

	async Task CheckAsync(string source, char typed, string? expected, string extension = ".cs", TypingOptions? options = null)
	{
		int offset = source.IndexOf('|');
		string text = source.Remove(offset, 1);
		var id = NewId(extension);
		await service.UpsertDocumentAsync(id, text, Token);
		var result = await service.CompleteTypingAsync(id, offset, typed, options ?? Options, Token);
		Assert.Equal(expected ?? source, result is null ? source : Apply(text, result));
	}

	[Theory]
	// Indentation.
	[InlineData("class A\n{\n    void M()\n    {\n        if (true)\n        |\n    }\n}\n", "class A\n{\n    void M()\n    {\n        if (true)\n            |\n    }\n}\n")]
	[InlineData("class A\n{\n    void M()\n    {\n        F();\n        |\n    }\n}\n", null)]
	[InlineData("class A\n{\n\tvoid M()\n\t{\n\t|\n\t}\n}\n", "class A\n{\n\tvoid M()\n\t{\n\t\t|\n\t}\n}\n")]
	[InlineData("class A\n{\n    void M()\n    {\n        F();\n        |}\n}\n", "class A\n{\n    void M()\n    {\n        F();\n    |}\n}\n")]
	// The end of a block.
	[InlineData("class A\n{\n|", "class A\n{\n    |\n}")]
	[InlineData("class A\n{\n    void M()\n    {\n    |\n}\n", "class A\n{\n    void M()\n    {\n        |\n    }\n}\n")]
	[InlineData("class A\n{\n    void M() {\n    |\n}\n", "class A\n{\n    void M() {\n        |\n    }\n}\n")]
	[InlineData("class A\n{\n    void M() {\n    |}\n}\n", "class A\n{\n    void M() {\n        |\n    }\n}\n")]
	[InlineData("class A\n{\n    void M()\n    {\n        if (true) {\n        |\n    }\n}\n", "class A\n{\n    void M()\n    {\n        if (true) {\n            |\n        }\n    }\n}\n")]
	[InlineData("#region X\n|\nclass A { }\n", "#region X\n|\n#endregion\nclass A { }\n")]
	[InlineData("#region X\n|\nclass A { }\n#endregion\n", null)]
	// Comments.
	[InlineData("class A\n{\n    /// <summary>One\n    |\n    void M() { }\n}\n", "class A\n{\n    /// <summary>One\n    /// |\n    void M() { }\n}\n")]
	[InlineData("/*\n|\n*/\nclass A { }\n", "/*\n * |\n*/\nclass A { }\n")]
	[InlineData("/* One\n * two\n |\n */\nclass A { }\n", "/* One\n * two\n * |\n */\nclass A { }\n")]
	[InlineData("/* One */\n|\nclass A { }\n", null)]
	// Strings.
	[InlineData("class A\n{\n    string s = \"one \n    |two\";\n}\n", "class A\n{\n    string s = \"one \" +\n        \"|two\";\n}\n")]
	[InlineData("class A\n{\n    string s = \"one\n    | two\";\n}\n", "class A\n{\n    string s = \"one\" +\n        \"| two\";\n}\n")]
	[InlineData("class A\n{\n    string s = $\"one \n    |{1}two\";\n}\n", null)]
	[InlineData("class A\n{\n    string s = $\"{1} one \n    |two\";\n}\n", "class A\n{\n    string s = $\"{1} one \" +\n        $\"|two\";\n}\n")]
	[InlineData("class A\n{\n    void M() => F(() => {\n    |\n}\n", "class A\n{\n    void M() => F(() => {\n        |\n    }\n}\n")]
	[InlineData("class A\n{\n    string s = @\"one\n    |two\";\n}\n", null)]
	public Task EnterInCSharp(string source, string? expected) => CheckAsync(source, '\n', expected);

	[Theory]
	[InlineData("class A\n{\n    void M()\n    {\n        if (true)\n            {|\n    }\n}\n", '{', "class A\n{\n    void M()\n    {\n        if (true)\n        {|\n    }\n}\n")]
	[InlineData("class A\n{\n    void M(int x)\n    {\n        switch (x)\n        {\n            case 1:\n                break;\n                case 2:|\n        }\n    }\n}\n", ':', "class A\n{\n    void M(int x)\n    {\n        switch (x)\n        {\n            case 1:\n                break;\n            case 2:|\n        }\n    }\n}\n")]
	[InlineData("class A\n{\n    ///|\n    int M(int first) => 0;\n}\n", '/', "class A\n{\n    /// <summary>\n    /// |\n    /// </summary>\n    /// <param name=\"first\"></param>\n    /// <returns></returns>\n    int M(int first) => 0;\n}\n")]
	[InlineData("class A\n{\n    /// <summary>|\n    void M() { }\n}\n", '>', "class A\n{\n    /// <summary>|</summary>\n    void M() { }\n}\n")]
	[InlineData("class A\n{\n    /// <summary><b>|</summary>\n    void M() { }\n}\n", '>', "class A\n{\n    /// <summary><b>|</b></summary>\n    void M() { }\n}\n")]
	[InlineData("class A\n{\n    /// <summary></summary>|\n    void M() { }\n}\n", '>', null)]
	[InlineData("class A\n{\n    bool M(int a) => a >|\n}\n", '>', null)]
	public Task OtherCharactersInCSharp(string source, char typed, string? expected) => CheckAsync(source, typed, expected);

	[Theory]
	[InlineData("Class A\n    Sub M()\n    |\nEnd Class\n", '\n', "Class A\n    Sub M()\n        |\n    End Sub\nEnd Class\n")]
	[InlineData("Class A\n    Sub M()\n        If True Then\n        |\n    End Sub\nEnd Class\n", '\n', "Class A\n    Sub M()\n        If True Then\n            |\n        End If\n    End Sub\nEnd Class\n")]
	[InlineData("Class A\n    Sub M()\n        For i = 1 To 2\n        |\n    End Sub\nEnd Class\n", '\n', "Class A\n    Sub M()\n        For i = 1 To 2\n            |\n        Next\n    End Sub\nEnd Class\n")]
	[InlineData("Class A\n    Sub M()\n        If True Then\n            F()\n            Else\n            |\n        End If\n    End Sub\nEnd Class\n", '\n', "Class A\n    Sub M()\n        If True Then\n            F()\n        Else\n            |\n        End If\n    End Sub\nEnd Class\n")]
	[InlineData("Class A\n    '''|\n    Sub M(first As Integer)\n    End Sub\nEnd Class\n", '\'', "Class A\n    ''' <summary>\n    ''' |\n    ''' </summary>\n    ''' <param name=\"first\"></param>\n    Sub M(first As Integer)\n    End Sub\nEnd Class\n")]
	public Task VisualBasic(string source, char typed, string? expected) => CheckAsync(source, typed, expected, ".vb");

	[Fact]
	public async Task TheOptionsAreFollowed()
	{
		await CheckAsync("class A\n{\n|", '\n', "class A\n{\n    |", options: Options with { InsertBlockEnd = false });
		await CheckAsync("class A\n{\n|", '\n', "class A\n{\n\t|\n}", options: Options with { UseTabs = true });
		await CheckAsync("class A\n{\n|", '\n', "class A\n{\n  |\n}", options: Options with { IndentationSize = 2 });
		await CheckAsync("class A\r\n{\r\n|", '\n', "class A\r\n{\r\n    |\r\n}");
	}

	/// <summary>Completing what was typed hands over the text without the characters typed since; completion can ask right after it.</summary>
	[Theory]
	[InlineData('C')]
	[InlineData(' ')]
	[InlineData(null)]
	public async Task CompletionBehindTheEndOfTheText_IsEmpty(char? typed)
	{
		var id = NewId(".cs");
		await service.UpsertDocumentAsync(id, "class A\n{\n}", Token);
		var result = typed is { } ch ? await service.GetCompletionsAsync(id, 40, ch, Token) : await service.GetCompletionsAsync(id, 40, Token);
		Assert.Empty(result.Items);
	}

	sealed class NamedEditor(TextEditor editor, string fileName) : AvalonEditTextEditorAdapter(editor)
	{
		public override FileName FileName { get; } = ICSharpCode.Core.FileName.Create(fileName);
	}

	/// <summary>Holds the answer back until the test lets it go.</summary>
	public class Late : DispatchProxy
	{
		public ILanguageServerFeatures? Real;
		public TaskCompletionSource Gate = new();
		/// <summary>When set, each answer waits for a gate of its own instead, which the test finds here.</summary>
		public System.Collections.Generic.List<(int Key, TaskCompletionSource Gate, Task Answer)>? Gates;
		/// <summary>The number of the last typed key.</summary>
		public int Key;

		protected override object? Invoke(MethodInfo? method, object?[]? args)
			=> method!.Name switch {
				nameof(ILanguageServerFeatures.CompleteTypingAsync) => Hold(gate => AnswerAsync(args!, gate)),
				nameof(ILanguageServerFeatures.FormatOnTypeAsync) => Gates == null
					? Real!.FormatOnTypeAsync((DocumentId)args![0]!, (int)args[1]!, (char)args[2]!, Options, default)
					: Hold(gate => FormatAsync(args!, gate)),
				_ => throw new NotSupportedException(method.Name),
			};

		Task<T> Hold<T>(Func<Task, Task<T>> answer)
		{
			if (Gates == null)
				return answer(Gate.Task);
			var gate = new TaskCompletionSource();
			var held = answer(gate.Task);
			Gates.Add((Key, gate, held));
			return held;
		}

		async Task<TypingResult?> AnswerAsync(object?[] args, Task gate)
		{
			var result = await Real!.CompleteTypingAsync((DocumentId)args[0]!, (int)args[1]!, (char)args[2]!, Options, default);
			await gate;
			return result;
		}

		async Task<System.Collections.Generic.IReadOnlyList<TextEdit>> FormatAsync(object?[] args, Task gate)
		{
			var result = await Real!.FormatOnTypeAsync((DocumentId)args[0]!, (int)args[1]!, (char)args[2]!, Options, default);
			await gate;
			return result;
		}
	}

	[UITheory]
	[InlineData("", "class A\n{\n    |\n}")]
	[InlineData("int x;", "class A\n{\n    int x;|\n}")]
	public async Task WhoTypesOnGetsTheEndOfTheBlockBehindIt(string typedSince, string expected)
	{
		var control = new TextEditor { Text = "class A\n{\n" };
		control.CaretOffset = control.Document.TextLength;
		var editor = new NamedEditor(control, NewId(".cs").FileName);
		var features = DispatchProxy.Create<ILanguageServerFeatures, Late>();
		var late = (Late)(object)features;
		late.Real = service;

		var completing = TypingAssistance.CompleteAsync(editor, service, features, '\n');
		control.Document.Insert(control.CaretOffset, typedSince);
		late.Gate.SetResult();
		await completing;

		Assert.Equal(expected, control.Text.Insert(control.CaretOffset, "|"));
	}

	/// <summary>Types into an editor as CodeEditor passes it on. "\b" is Backspace, "\u001a" Undo.</summary>
	/// <param name="waits">False for a user who types on before any answer has come.</param>
	/// <param name="keysLate">Above 0, an answer comes when so many more keys were typed, and the last ones after the last key.</param>
	async Task<string> TypeAsync(string source, string keys, bool waits, int keysLate = 0)
	{
		int offset = source.IndexOf('|');
		var control = new TextEditor { Text = source.Remove(offset, 1), CaretOffset = offset };
		var editor = new NamedEditor(control, NewId(".cs").FileName);
		var features = DispatchProxy.Create<ILanguageServerFeatures, Late>();
		var late = (Late)(object)features;
		late.Real = service;
		if (waits)
			late.Gate.SetResult();
		if (keysLate > 0)
			late.Gates = new();
		// Lets the answers go that are old enough, and what they lead to happen.
		async Task ReleaseAsync(int key)
		{
			await Task.Delay(5);
			while (late.Gates!.FindIndex(held => held.Key <= key) is >= 0 and var next) {
				var (_, gate, answer) = late.Gates[next];
				late.Gates.RemoveAt(next);
				gate.SetResult();
				await answer;
				await Task.Delay(5);
			}
		}
		var completions = new System.Collections.Generic.List<Task>();
		void Format(char c)
		{
			if (service.FormattingTriggerCharacters.Contains(c))
				completions.Add(TypingAssistance.FormatAsync(editor, service, features, c));
		}
		control.TextArea.TextEntering += (_, e) => {
			if (e.Handled = e.Text == "}" && TypingAssistance.TypeOver(editor, '}'))
				Format('}');
		};
		control.TextArea.TextEntered += (_, e) => {
			if (service.TypingCharacters.Contains(e.Text[0]))
				completions.Add(TypingAssistance.CompleteAsync(editor, service, features, e.Text[0]));
			Format(e.Text[0]);
		};
		foreach (char key in keys) {
			if (key == '\b')
				control.Document.Remove(--control.CaretOffset, 1);
			else if (key == '\u001a')
				control.Undo();
			else
				control.TextArea.PerformTextInput(key.ToString());
			if (waits)
				await Task.WhenAll(completions);
			if (keysLate > 0)
				await ReleaseAsync(late.Key++ - keysLate);
		}
		if (!waits)
			late.Gate.SetResult();
		var all = Task.WhenAll(completions);
		while (keysLate > 0 && !all.IsCompleted)
			await ReleaseAsync(int.MaxValue);
		await all;
		return control.Text.Insert(control.CaretOffset, "|").ReplaceLineEndings("\n");
	}

	[UITheory]
	[InlineData("|", "if (true)\n{\nF();\n}", "if (true)\n{\n    F();\n}|")]
	[InlineData("class A\n{\n    void M()\n    {\n        |\n    }\n}\n", "if (true)\n{\nF();\n}", "class A\n{\n    void M()\n    {\n        if (true)\n        {\n            F();\n        }|\n    }\n}\n")]
	// Blocks in a block.
	[InlineData("|", "class A\n{\nvoid M()\n{\nF();\n}\n}", "class A\n{\n    void M()\n    {\n        F();\n    }\n}|")]
	// The end of a block that was opened in its line is typed, and so is a brace that the user wrote.
	[InlineData("|", "if (true)\n{\nF(new[] { 1 });\n}", "if (true)\n{\n    F(new[] { 1 });\n}|")]
	[InlineData("|", "class A\n{\npublic int X { get; set; }\n}", "class A\n{\n    public int X { get; set; }\n}|")]
	[InlineData("class A\n{\n    void M() { F(); |\n}\n", "}", "class A\n{\n    void M() { F(); }|\n}\n")]
	// A block that is written in one line stays there: in a block with an inserted end, and in one of the user.
	[InlineData("|", "if (true)\n{\nif (a) { F(); }\n}", "if (true)\n{\n    if (a) { F(); }\n}|")]
	[InlineData("|", "if (true)\n{\nif (a) { F(); G(); }\nH();\n}", "if (true)\n{\n    if (a) { F(); G(); }\n    H();\n}|")]
	[InlineData("|", "if (true)\n{\nvar f = x => { F(); };\n}", "if (true)\n{\n    var f = x => { F(); };\n}|")]
	[InlineData("|", "if (true)\n{\nfor (;;) { F(); }\n}", "if (true)\n{\n    for (; ; ) { F(); }\n}|")]
	[InlineData("class A\n{\n    void M()\n    {\n        |\n    }\n}\n", "if (a) { F(); }", "class A\n{\n    void M()\n    {\n        if (a) { F(); }|\n    }\n}\n")]
	[InlineData("class A\n{\n    void M()\n    {\n        |\n    }\n}\n", "x = y => { F(); };", "class A\n{\n    void M()\n    {\n        x = y => { F(); };|\n    }\n}\n")]
	// A statement is formatted as before.
	[InlineData("class A\n{\n    void M()\n    {\n        |\n    }\n}\n", "x=1;", "class A\n{\n    void M()\n    {\n        x = 1;|\n    }\n}\n")]
	public async Task ATypedClosingBrace_GoesOverTheOneThatWasInserted(string source, string keys, string expected)
	{
		Assert.Equal(expected, await TypeAsync(source, keys, waits: true));
		// The same text for a fast typist, or a slow language service.
		Assert.Equal(expected.Replace("|", ""), (await TypeAsync(source, keys, waits: false)).Replace("|", ""));
	}

	/// <summary>Each answer comes while the user types the next keys.</summary>
	[UITheory]
	[InlineData("class A\n{\nvoid M()\n{\nif (true)\n{\nConsole.WriteLine();\n}\n}\n}", "class A\n{\n    void M()\n    {\n        if (true)\n        {\n            Console.WriteLine();\n        }\n    }\n}")]
	[InlineData("class A\n{\nvoid M()\n{\nif (a) { F(); }\nx=1;\nG();\n}\nint y;\n}", "class A\n{\n    void M()\n    {\n        if (a) { F(); }\n        x = 1;\n        G();\n    }\n    int y;\n}")]
	public async Task ALateAnswer_StillIndentsTheBlock(string keys, string expected)
	{
		string wrong = "";
		foreach (int keysLate in new[] { 1, 3, 8 }) {
			string text = (await TypeAsync("|", keys, waits: false, keysLate)).Replace("|", "");
			if (text != expected)
				wrong += $"\n{keysLate} keys late:\n{text}";
		}
		Assert.True(wrong == "", wrong);
	}

	[UITheory]
	[InlineData("{", "{|")]
	[InlineData("{\n", "{\n    |\n}")]
	[InlineData("{\n}\b", "{\n|")] // Backspace takes the brace
	[InlineData("{\n}\b}", "{\n}|")]
	[InlineData("{\n}\u001a", "{\n    |\n}")] // Undo gives the empty line back
	[InlineData("{\n}}", "{\n}}|")] // only once
	public async Task TheInsertedBrace_IsAnOrdinaryOneAfterwards(string keys, string expected)
	{
		string result = await TypeAsync("|", keys, waits: true);
		if (keys.EndsWith('\u001a')) // where Undo leaves the caret is the editor's matter
			Assert.Equal(expected.Replace("|", ""), result.Replace("|", ""));
		else
			Assert.Equal(expected, result);
	}
}

/// <summary>The blanks after a line break belong to the code, but in a string to its value.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class EnterInAStringTests : IDisposable
{
	public EnterInAStringTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	[UITheory]
	[InlineData(false, "    s = \"one\n    |two\";")]
	[InlineData(true, "    s = \"one\n    |  two\";")]
	public void EnterKeepsTheBlanksOfAString(bool inString, string expected)
	{
		var control = new TextEditor { Text = "    s = \"one  two\";" };
		control.CaretOffset = control.Text.IndexOf("  two", StringComparison.Ordinal);
		var type = Assembly.Load("ICSharpCode.AvalonEdit.AddIn").GetType("ICSharpCode.AvalonEdit.AddIn.CodeEditorAdapter+OptionControlledIndentationStrategy", throwOnError: true)!;
		var strategy = (ICSharpCode.AvalonEdit.Indentation.IIndentationStrategy)Activator.CreateInstance(type, new AvalonEditTextEditorAdapter(control), new DefaultFormattingStrategy())!;
		type.GetProperty("BreaksString", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(strategy, inString);
		control.TextArea.IndentationStrategy = strategy;

		control.TextArea.PerformTextInput("\n");

		Assert.Equal(expected, control.Text.Insert(control.CaretOffset, "|").ReplaceLineEndings("\n"));
	}
}
