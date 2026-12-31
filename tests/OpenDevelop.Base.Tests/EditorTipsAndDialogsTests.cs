using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.AddIn.ContextActions;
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

	/// <summary>The light bulb and a tip stayed on the screen, over another document, when a floating window was moved.</summary>
	[UIFact]
	public void AMovedWindowClosesTheBulbAndTheTipOfItsEditor()
	{
		using var editor = new CodeEditorView();
		var first = new Window { Content = editor };
		editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
		Assert.True(MoveClosesBoth(first));

		// The document is docked: the editor has another window.
		first.Content = null;
		var second = new Window { Content = editor };
		editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
		Assert.True(MoveClosesBoth(second));
		Assert.False(MoveClosesBoth(first));

		editor.Dispose();
		Assert.False(MoveClosesBoth(second));

		bool MoveClosesBoth(Window window)
		{
			const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
			var renderer = typeof(CodeEditorView).GetField("contextActionsRenderer", Any)!.GetValue(editor)!;
			var bulb = renderer.GetType().GetField("popup", Any)!;
			var shown = new ContextActionsBulbPopup(editor.TextArea) { ViewModel = (ContextActionsBulbViewModel)RuntimeHelpers.GetUninitializedObject(typeof(ContextActionsBulbViewModel)) };
			bulb.SetValue(renderer, shown);
			Tip.SetValue(editor, new Popup());
			typeof(Window).GetMethod("OnLocationChanged", Any)!.Invoke(window, [EventArgs.Empty]);
			Assert.Equal(shown.ViewModel == null, Tip.GetValue(editor) == null);
			return shown.ViewModel == null;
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
