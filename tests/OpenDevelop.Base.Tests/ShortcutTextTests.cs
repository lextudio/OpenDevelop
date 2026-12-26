using System;
using System.Windows.Input;
using ICSharpCode.Core.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ShortcutTextTests
{
	[Theory]
	[InlineData(Key.OemTilde, ModifierKeys.Control, "Ctrl+`")]
	[InlineData(Key.OemPeriod, ModifierKeys.Control, "Ctrl+.")]
	[InlineData(Key.S, ModifierKeys.Control, "Ctrl+S")]
	[InlineData(Key.F8, ModifierKeys.None, "F8")]
	public void AShortcutReadsAsTheKeyDoes(Key key, ModifierKeys modifiers, string expected)
	{
		string text = MenuService.GetDisplayStringForShortcut(new KeyGesture(key, modifiers));
		if (OperatingSystem.IsWindows() && key.ToString().StartsWith("Oem", StringComparison.Ordinal))
			Assert.DoesNotContain("Oem", text); // the keyboard layout decides
		else
			Assert.Equal(expected, text);
	}
}
