using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Extensibility;
using Xunit;

namespace OpenDevelop.Base.Tests;

// KnownViewOptions.ProhibitUserInput as the IDE reports it: whether the user can type anywhere in the editor.
public class EditorViewOptionsTests
{
	[Xunit.UIFactAttribute]
	public void AReadOnlyEditor_ProhibitsUserInput()
	{
		var editor = new TextEditor { Document = new TextDocument("abc") };
		Assert.False(SDExtensibilityHost.ProhibitsUserInput(editor.TextArea));
		editor.IsReadOnly = true;
		Assert.True(SDExtensibilityHost.ProhibitsUserInput(editor.TextArea));
	}
}
