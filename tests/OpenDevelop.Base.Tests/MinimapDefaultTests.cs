using System;
using System.Windows;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class MinimapDefaultTests : IDisposable
{
	public MinimapDefaultTests() => SD.InitializeForUnitTests();
	public void Dispose() => SD.TearDownForUnitTests();

	/// <summary>
	/// The minimap is off by default, but the editor follows subsequent option changes.
	/// </summary>
	[UIFact]
	public void Minimap_is_off_by_default()
	{
		var options = new CodeEditorOptions();
		Assert.False(options.ShowMinimap);

		var editor = new TextEditor { Text = "one\ntwo\nthree\n" };
		options.BindToTextEditor(editor);
		editor.Measure(new Size(500, 200));
		editor.Arrange(new Rect(0, 0, 500, 200));
		editor.UpdateLayout();

		Assert.False(EditorMinimap.GetIsShown(editor));

		options.ShowMinimap = true;
		Assert.True(EditorMinimap.GetIsShown(editor));

		options.ShowMinimap = false;
		Assert.False(EditorMinimap.GetIsShown(editor));

		// These options hear of each change of the editor options of the process, also in a later test with another UI thread.
		editor.Options = new TextEditorOptions();
	}
}
