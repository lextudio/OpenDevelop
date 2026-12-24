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
}
