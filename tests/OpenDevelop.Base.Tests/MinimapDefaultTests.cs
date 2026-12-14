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
	/// The minimap is on by default: the editor option starts true, and binding it shows the
	/// minimap of a new editor. Turning the option off hides it again.
	/// </summary>
	[UIFact]
	public void Minimap_is_on_by_default()
	{
		var options = new CodeEditorOptions();
		Assert.True(options.ShowMinimap);

		var editor = new TextEditor { Text = "one\ntwo\nthree\n" };
		options.BindToTextEditor(editor);
		editor.Measure(new Size(500, 200));
		editor.Arrange(new Rect(0, 0, 500, 200));
		editor.UpdateLayout();

		Assert.True(EditorMinimap.GetIsShown(editor));

		options.ShowMinimap = false;
		Assert.False(EditorMinimap.GetIsShown(editor));

		options.ShowMinimap = true;
		Assert.True(EditorMinimap.GetIsShown(editor));
	}
}
