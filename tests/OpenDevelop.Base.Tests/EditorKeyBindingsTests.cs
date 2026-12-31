using System.Windows.Input;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>EditorKeyBindings on a real AvalonEdit TextArea: the commands, applying an override, resetting, and attaching twice.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class EditorKeyBindingsTests : IDisposable
{
	const string DeleteNextWord = "editor:EditingCommands.DeleteNextWord";

	public EditorKeyBindingsTests() => KeyBindingService.Default.ResetAll();
	public void Dispose() => KeyBindingService.Default.ResetAll();

	static List<(Key Key, ModifierKeys Modifiers)> Gestures(TextArea textArea, string commandKey) =>
		new[] { textArea.DefaultInputHandler.CaretNavigation.InputBindings, textArea.DefaultInputHandler.Editing.InputBindings }
			.SelectMany(l => l).OfType<KeyBinding>()
			.Where(b => EditorKeyBindings.KeyFor(b.Command) == commandKey)
			.Select(b => (b.Key, b.Modifiers)).ToList();

	[Xunit.UIFactAttribute]
	public void TheDescribedCommands_ExcludeTheTextEntryOnes_AndHaveReadableNamesAndDefaults()
	{
		var commands = EditorKeyBindings.Describe().ToList();
		Assert.DoesNotContain(commands, c => c.Key.Contains("EnterParagraphBreak") || c.Key.Contains("EnterLineBreak") || c.Key.Contains("TabForward") || c.Key.Contains("TabBackward"));
		var delete = commands.Single(c => c.Key == DeleteNextWord);
		Assert.Equal("Delete Next Word", delete.Name);
		Assert.Equal("Ctrl+Delete", delete.DefaultGesture);
		Assert.All(commands, c => Assert.Equal("Text editor", c.Scope));
	}

	/// <summary>A newer AvalonEdit may bring commands of its own; they need a text too, or the Keyboard page shows them in English.</summary>
	[Xunit.UIFactAttribute]
	public void EveryDescribedCommand_HasATextThatCanBeTranslated()
	{
		var texts = System.Xml.Linq.XDocument.Load(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "resources", "StringResources.resx")).Root!
			.Elements("data").Select(data => (string)data.Attribute("name")!).ToHashSet();
		var names = EditorKeyBindings.Describe().Select(command => command.Key[(command.Key.LastIndexOf('.') + 1)..]).ToList();
		Assert.NotEmpty(names);
		// The light bulb takes the text of its tip.
		Assert.DoesNotContain(names, name => name != "Delete" && name != EditorKeyBindings.QuickActionsKey && !texts.Contains("Dialog.Options.IDEOptions.Keyboard.Editor." + name));
	}

	[Xunit.UIFactAttribute]
	public void AnOverride_IsAppliedAtOnce_AndAResetBringsTheOriginalBack()
	{
		var textArea = new TextArea();
		EditorKeyBindings.Attach(textArea);
		Assert.Equal(new[] { (Key.Delete, ModifierKeys.Control) }, Gestures(textArea, DeleteNextWord));

		KeyBindingService.Default.SetOverride(DeleteNextWord, "Ctrl+Shift+D");
		Assert.Equal(new[] { (Key.D, ModifierKeys.Control | ModifierKeys.Shift) }, Gestures(textArea, DeleteNextWord));

		KeyBindingService.Default.SetOverride(DeleteNextWord, "");
		Assert.Empty(Gestures(textArea, DeleteNextWord));

		KeyBindingService.Default.ResetOverride(DeleteNextWord);
		Assert.Equal(new[] { (Key.Delete, ModifierKeys.Control) }, Gestures(textArea, DeleteNextWord));
	}

	[Xunit.UIFactAttribute]
	public void AttachingTwice_KeepsTheOriginals_SoAResetStillWorks()
	{
		var textArea = new TextArea();
		EditorKeyBindings.Attach(textArea);
		KeyBindingService.Default.SetOverride(DeleteNextWord, "Ctrl+Shift+D");

		EditorKeyBindings.Attach(textArea); // a second attach must not take the overridden state for the originals

		KeyBindingService.Default.ResetOverride(DeleteNextWord);
		Assert.Equal(new[] { (Key.Delete, ModifierKeys.Control) }, Gestures(textArea, DeleteNextWord));
	}

	[Xunit.UIFactAttribute]
	public void TheTextEntryKeys_AreNeverTouched()
	{
		var textArea = new TextArea();
		EditorKeyBindings.Attach(textArea);
		KeyBindingService.Default.SetOverride("editor:EditingCommands.EnterParagraphBreak", "F2"); // not a command of the page: ignored here
		Assert.Contains((Key.Enter, ModifierKeys.None), Gestures(textArea, "editor:EditingCommands.EnterParagraphBreak"));
	}
}
