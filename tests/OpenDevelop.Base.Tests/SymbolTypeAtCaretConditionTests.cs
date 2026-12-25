using ICSharpCode.AvalonEdit;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Internal.ConditionEvaluators;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class SymbolTypeAtCaretConditionTests : IDisposable
{
	public SymbolTypeAtCaretConditionTests() => SD.InitializeForUnitTests();
	public void Dispose() => SD.TearDownForUnitTests();

	sealed class Editor(TextEditor editor) : AvalonEditTextEditorAdapter(editor)
	{
		public override FileName FileName => FileName.Create("/tmp/Program.cs");
	}

	[UIFact]
	public void AnEditorThatIsClosingHasNoSymbol()
	{
		// WPF asks the menus for their state at any time, also between the end of an editor's document and its own; an exception here showed an
		// error box, whose message loop asked the menus again, until the stack overflowed (CI run 51519464760, Windows).
		var registry = new LanguageServiceRegistry();
		using var registration = registry.RegisterExtension(".cs", new FakeLanguageService());
		SD.Services.AddService(typeof(LanguageServiceRegistry), registry);
		var text = new TextEditor();
		var editor = new Editor(text);
		text.Document = null;

		Assert.False(new SymbolTypeAtCaretConditionEvaluator().IsValid(editor, new Condition("SymbolTypeAtCaret", new Properties(), null!)));
	}

	[UIFact]
	public async Task AMenuThatWaitsKnowsTheSymbolTheFirstTime()
	{
		var kind = new TaskCompletionSource<SymbolKindInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var registry = new LanguageServiceRegistry();
		using var registration = registry.RegisterExtension(".cs", new FakeLanguageService { SymbolKind = kind.Task });
		SD.Services.AddService(typeof(LanguageServiceRegistry), registry);
		var editor = new Editor(new TextEditor { Text = "class C { }" });

		// A slow language service does not hold the menu for long.
		await SymbolTypeAtCaretConditionEvaluator.PrepareAsync(editor, TimeSpan.FromMilliseconds(20));
		Assert.Equal("", SymbolTypeAtCaretConditionEvaluator.SymbolKindOf(editor));

		var prepared = SymbolTypeAtCaretConditionEvaluator.PrepareAsync(editor, TimeSpan.FromMinutes(1));
		kind.SetResult(new SymbolKindInfo(isMember: false, isType: true, isNamespace: false, isLocal: false, hasSourceLocation: true));
		await prepared;
		Assert.Equal("type", SymbolTypeAtCaretConditionEvaluator.SymbolKindOf(editor));
	}
}
