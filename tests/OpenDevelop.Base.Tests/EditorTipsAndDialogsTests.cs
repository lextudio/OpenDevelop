using System.Reflection;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using ICSharpCode.AvalonEdit.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The tips and lists of the editor are windows of their own: one that is open would stay above a dialog.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class EditorTipsAndDialogsTests : IDisposable
{
	static readonly FieldInfo Tip = typeof(CodeEditorView).GetField("popupToolTip", BindingFlags.Instance | BindingFlags.NonPublic)!;

	public EditorTipsAndDialogsTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();

	[UIFact]
	public void ADialogClosesTheTipOfTheEditor()
	{
		using var editor = new CodeEditorView();
		Tip.SetValue(editor, new Popup());
		ComponentDispatcher.PushModal();
		try {
			Assert.Null(Tip.GetValue(editor));
		} finally {
			ComponentDispatcher.PopModal();
		}
	}

	[UIFact]
	public void AClosedEditorDoesNotListenAnyMore()
	{
		var editor = new CodeEditorView();
		editor.Dispose();
		var popup = new Popup();
		Tip.SetValue(editor, popup);
		ComponentDispatcher.PushModal();
		ComponentDispatcher.PopModal();
		Assert.Same(popup, Tip.GetValue(editor));
	}
}
