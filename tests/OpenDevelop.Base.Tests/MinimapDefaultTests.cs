using System;
using System.Windows;
using ICSharpCode.AvalonEdit;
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
	/// The minimap is opt-in: the editor option starts false, and binding it keeps a new editor
	/// off. Both editor templates keep their minimap collapsed until that option becomes true.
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

		Assert.False(editor.ShowMinimap);

		options.ShowMinimap = true;
		Assert.True(editor.ShowMinimap);

		options.ShowMinimap = false;
		Assert.False(editor.ShowMinimap);
	}
}
