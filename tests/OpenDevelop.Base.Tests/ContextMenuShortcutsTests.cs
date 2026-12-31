using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The commands that are only in the editor's context menu (Run to Cursor) have their shortcuts while that menu is closed too, but only while
/// an editor has the focus: MenuService.RegisterContextMenuShortcuts.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ContextMenuShortcutsTests : IDisposable
{
	const string MainMenu = "/Test/Shortcuts/MainMenu";
	const string EditorMenu = "/Test/Shortcuts/ContextMenu";
	const string Manifest = """
<AddIn name="ShortcutTest">
  <Manifest><Identity name="ShortcutTest" version="1.0"/></Manifest>
  <Path name="/Test/Shortcuts/MainMenu">
    <MenuItem id="Both" label="Both" command="Both" shortcut="F8"/>
  </Path>
  <Path name="/Test/Shortcuts/ContextMenu">
    <MenuItem id="Both" label="Both" command="Both" shortcut="F8"/>
    <MenuItem id="S" type="Separator"/>
    <Condition name="ShortcutTestDebugging" action="Exclude">
      <MenuItem id="Run" label="Run" command="Run" shortcut="Control|F10"/>
    </Condition>
    <MenuItem id="Sub" label="Sub" type="Menu">
      <MenuItem id="Nested" label="Nested" command="Nested"/>
    </MenuItem>
  </Path>
</AddIn>
""";

	sealed class CountingCommand : ICommand
	{
		public int Executed;
		public event EventHandler? CanExecuteChanged { add { } remove { } }
		public bool CanExecute(object? parameter) => true;
		public void Execute(object? parameter) => Executed++;
	}

	sealed class Debugging : IConditionEvaluator
	{
		public bool Value;
		public bool IsValid(object parameter, Condition condition) => Value;
	}

	readonly Func<string, ICommand> wellKnownCommands = CommandWrapper.WellKnownCommandCreator;
	readonly Dictionary<string, CountingCommand> commands = new() { ["Both"] = new(), ["Run"] = new(), ["Nested"] = new() };
	readonly Debugging debugging = new();
	readonly KeyBindingService service = new(null);
	bool editorFocused = true;

	public ContextMenuShortcutsTests()
	{
		SD.InitializeForUnitTests();
		CommandBarCustomization.Use(null);
		CommandWrapper.WellKnownCommandCreator = name => commands[name];
		KeyBindingService.SetDefault(service);
		var tree = (AddInTreeImpl)SD.GetRequiredService<IAddInTree>();
		Assert.True(tree.ConditionEvaluators.TryAdd("ShortcutTestDebugging", debugging));
		AddIn addIn = AddIn.Load(tree, new StringReader(Manifest));
		addIn.Enabled = true;
		tree.InsertAddIn(addIn);
	}

	public void Dispose()
	{
		CommandBarCustomization.Use(null);
		KeyBindingService.SetDefault(null);
		CommandWrapper.WellKnownCommandCreator = wellKnownCommands;
		SD.TearDownForUnitTests();
	}

	Border NewWindow()
	{
		var window = new Border();
		MenuService.CreateMenuItems(window, null, MainMenu, "MainMenu", immediatelyExpandMenuBuildersForShortcuts: true);
		Register(window);
		return window;
	}

	void Register(Border window) => MenuService.RegisterContextMenuShortcuts(window, EditorMenu, () => editorFocused);

	/// <summary>What a key press does: it runs the one binding of the gesture, if that can execute.</summary>
	static bool Press(Border window, Key key, ModifierKeys modifiers = ModifierKeys.None)
	{
		var binding = window.InputBindings.OfType<InputBinding>().SingleOrDefault(b => b.Gesture is KeyGesture g && g.Key == key && g.Modifiers == modifiers);
		if (binding == null || !binding.Command.CanExecute(null))
			return false;
		binding.Command.Execute(null);
		return true;
	}

	[Xunit.UIFact]
	public void ACommandOnlyInTheContextMenu_HasItsShortcut_WhileAnEditorHasTheFocusAndItsConditionHolds()
	{
		Border window = NewWindow();

		Assert.False(Press(window, Key.F10, ModifierKeys.Control)); // not debugging
		debugging.Value = true;
		Assert.True(Press(window, Key.F10, ModifierKeys.Control));
		editorFocused = false;
		Assert.False(Press(window, Key.F10, ModifierKeys.Control));

		Assert.Equal(1, commands["Run"].Executed);
	}

	[Xunit.UIFact]
	public void ACommandInBothMenus_StaysThatOfTheMainMenu_AndRunsOnce()
	{
		Border window = NewWindow();
		editorFocused = false;

		Assert.True(Press(window, Key.F8));

		Assert.Equal(1, commands["Both"].Executed);
	}

	[Xunit.UIFact]
	public void AChangedKeyAppliesAtOnce_AlsoAChordAndInASubmenu()
	{
		Border window = NewWindow();
		debugging.Value = true;

		service.SetOverride("routed:Run", "Ctrl+F9");
		service.SetOverride("routed:Nested", "Ctrl+K, Ctrl+N");

		Assert.False(Press(window, Key.F10, ModifierKeys.Control));
		Assert.True(Press(window, Key.F9, ModifierKeys.Control));
		Assert.True(service.TryRunChord(window, "Ctrl+K", "Ctrl+N", out bool executed));
		Assert.True(executed);
	}

	[Xunit.UIFact]
	public void AnItemTheUserRemovedKeepsItsShortcut_AndRegisteringAgainAddsNoSecondBinding()
	{
		CommandBarCustomization.ChangeItems(EditorMenu, null, (items, _) => items.RemoveAll(i => i.Id == "Run"));
		Border window = NewWindow();
		debugging.Value = true;
		int count = window.InputBindings.Count;

		Register(window);

		Assert.Equal(count, window.InputBindings.Count);
		Assert.True(Press(window, Key.F10, ModifierKeys.Control));
		Assert.Equal(1, commands["Run"].Executed);
	}
}
