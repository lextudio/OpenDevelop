using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class InlineTextEditKeysTests
{
	[Theory]
	[InlineData(Key.Enter, ModifierKeys.None, true, InlineTextEditKeyAction.Commit)]
	[InlineData(Key.Enter, ModifierKeys.Shift, true, InlineTextEditKeyAction.InsertNewline)]
	[InlineData(Key.Enter, ModifierKeys.Shift | ModifierKeys.Control, true, InlineTextEditKeyAction.InsertNewline)]
	[InlineData(Key.Enter, ModifierKeys.Shift, false, InlineTextEditKeyAction.Commit)]
	[InlineData(Key.Enter, ModifierKeys.Control, true, InlineTextEditKeyAction.Commit)]
	[InlineData(Key.Escape, ModifierKeys.None, true, InlineTextEditKeyAction.Cancel)]
	[InlineData(Key.Escape, ModifierKeys.Shift, false, InlineTextEditKeyAction.Cancel)]
	[InlineData(Key.A, ModifierKeys.Shift, true, InlineTextEditKeyAction.None)]
	public void FollowsTheInPlaceEditorKeyContract(Key key, ModifierKeys modifiers, bool acceptsNewlines, InlineTextEditKeyAction expected)
		=> Assert.Equal(expected, InlineTextEditKeys.Resolve(key, modifiers, acceptsNewlines));

	[Theory]
	[InlineData(Key.A, ModifierKeys.None, true)]
	[InlineData(Key.D7, ModifierKeys.Shift, true)]
	[InlineData(Key.Space, ModifierKeys.None, true)]
	[InlineData(Key.Q, ModifierKeys.Control | ModifierKeys.Alt, true)]
	[InlineData(Key.ImeProcessed, ModifierKeys.None, true)]
	[InlineData(Key.DeadCharProcessed, ModifierKeys.None, true)]
	[InlineData(Key.None, ModifierKeys.None, true)]
	[InlineData(Key.System, ModifierKeys.Alt, true)]
	[InlineData(Key.Left, ModifierKeys.None, false)]
	[InlineData(Key.Delete, ModifierKeys.None, false)]
	[InlineData(Key.F5, ModifierKeys.None, false)]
	[InlineData(Key.Z, ModifierKeys.Control, false)]
	[InlineData(Key.Z, ModifierKeys.Windows, false)]
	public void OnlyKeysThatBringNoText_AreKeptFromTheDesigner(Key key, ModifierKeys modifiers, bool expected)
		=> Assert.Equal(expected, InlineTextEditKeys.CanBringText(key, modifiers));

	[Fact]
	public void AKeyOfTheInputMethod_IsItsOwn_OnWindows()
	{
		Assert.Equal(Key.ImeProcessed, InlineTextEditKeys.KeyOf(Key.ImeProcessed, Key.Enter, onWindows: true));
		Assert.Equal(Key.Enter, InlineTextEditKeys.KeyOf(Key.ImeProcessed, Key.Enter, onWindows: false));
		Assert.Equal(Key.Escape, InlineTextEditKeys.KeyOf(Key.Escape, Key.None, onWindows: true));
	}
}
