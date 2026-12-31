using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The key schemes: a layer between the manifests and the user's changes. The changes belong to a scheme, and an older KeyBindings.xml keeps working.
/// doc/technotes/keyboard-shortcuts.md.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class KeyBindingSchemesTests : IDisposable
{
	const string Build = "class:ICSharpCode.SharpDevelop.Project.Commands.Build";
	const string Breakpoint = "class:ICSharpCode.SharpDevelop.Project.Commands.ToggleBreakpointCommand";
	const string Clean = "class:ICSharpCode.SharpDevelop.Project.Commands.Clean";

	readonly string directory = Path.Combine(Path.GetTempPath(), "od-key-schemes-" + Guid.NewGuid().ToString("N"));
	string FilePath => Path.Combine(directory, "KeyBindings.xml");

	public KeyBindingSchemesTests() => Directory.CreateDirectory(directory);
	public void Dispose() => Directory.Delete(directory, true);

	KeyBindingService NewService() => new(FilePath, message => Assert.Fail(message)) { SchemeKeysProvider = KeyBindingSchemes.KeysOf };

	static IReadOnlyList<CommandCatalogEntry> Catalog()
	{
		var addIn = AddIn.Load(new AddInTreeImpl(null), new StringReader(@"
<AddIn name='Schemes.Test'>
  <Manifest><Identity name='Schemes.Test'/></Manifest>
  <Path name='/SharpDevelop/Workbench/MainMenu/Build'>
    <MenuItem id='Build' label='Build' class='ICSharpCode.SharpDevelop.Project.Commands.Build' shortcut='F8'/>
    <MenuItem id='Clean' label='Clean' class='ICSharpCode.SharpDevelop.Project.Commands.Clean'/>
    <MenuItem id='Breakpoint' label='Breakpoint' class='ICSharpCode.SharpDevelop.Project.Commands.ToggleBreakpointCommand' shortcut='F7'/>
  </Path>
</AddIn>"));
		addIn.Enabled = true;
		return CommandCatalog.Build(new[] { addIn });
	}

	sealed class Command : ICommand
	{
		public bool Can = true;
		public int Executed;
		public event EventHandler? CanExecuteChanged { add { } remove { } }
		public bool CanExecute(object? parameter) => Can;
		public void Execute(object? parameter) => Executed++;
	}

	[Fact]
	public void WithoutAChoiceTheKeysAreThoseOfVisualStudio()
	{
		var service = NewService();

		Assert.Equal(KeyBindingSchemes.VisualStudio, service.ActiveScheme);
		Assert.Equal("Ctrl+Shift+B", service.ResolveText(Build, "F8"));
		Assert.Equal("F5", service.ResolveText("class:Other", "F5"));
		Assert.Empty(service.UserOverrides);
		Assert.False(File.Exists(FilePath));
	}

	[Fact]
	public void AFileOfAnEarlierVersionKeepsItsChanges()
	{
		File.WriteAllText(FilePath, $"<KeyBindings version='1'><Command key='{Build}' gesture='F6'/><Command key='{Breakpoint}' gesture=''/></KeyBindings>");

		var service = NewService();

		Assert.Equal("F6", service.ResolveText(Build, "F8"));
		Assert.Null(service.ResolveText(Breakpoint, "F7"));
		Assert.Equal("Shift+F12", service.ResolveText("class:ICSharpCode.SharpDevelop.Editor.Commands.FindReferencesCommand", "F12"));
	}

	[Fact]
	public void EachSchemeKeepsItsOwnChanges()
	{
		var service = NewService();
		var model = new KeySchemesModel(Catalog(), service);
		Assert.False(model.IsDirty);
		model.Active.Assign(Clean, "Ctrl+Alt+Shift+C");
		model.Select(KeyBindingSchemes.SharpDevelop);
		Assert.Equal("F8", model.Active.Find(Build).Gesture);
		Assert.Null(model.Active.Find(Clean).Gesture);
		model.Active.Assign(Clean, "Ctrl+F8");
		Assert.True(model.IsDirty);
		model.Commit(service);

		service = NewService();
		Assert.Equal(KeyBindingSchemes.SharpDevelop, service.ActiveScheme);
		Assert.Equal("F8", service.ResolveText(Build, "F8"));
		Assert.Equal("Ctrl+F8", service.ResolveText(Clean, null));
		// An earlier version reads only what is directly below the root
		Assert.Equal("Ctrl+F8", Assert.Single(KeyBindingsFile.Load(FilePath).Overrides).Value);

		model = new KeySchemesModel(Catalog(), service);
		Assert.False(model.IsDirty);
		model.Select(KeyBindingSchemes.VisualStudio);
		Assert.True(model.IsDirty);
		model.Commit(service);
		Assert.True(KeyboardShortcutsModel.SameGesture("Ctrl+Alt+Shift+C", service.ResolveText(Clean, null)));
	}

	[Fact]
	public void ResetAllBringsBackTheKeysOfTheScheme()
	{
		var service = NewService();
		service.SetOverride(Build, "F6");
		var model = new KeySchemesModel(Catalog(), service);
		Assert.True(model.Active.Find(Build).IsCustomized);

		model.Active.ResetAll();
		model.Commit(service);

		Assert.Equal("Ctrl+Shift+B", service.ResolveText(Build, "F8"));
		Assert.Empty(service.UserOverrides);
	}

	[Fact]
	public void TheUserCanAddASchemeAndDeleteIt()
	{
		var service = NewService();
		var model = new KeySchemesModel(Catalog(), service);
		model.Select(KeyBindingSchemes.Rider);
		Assert.False(model.CanDelete);
		Assert.False(model.IsFree("rider"));
		Assert.False(model.IsFree("Visual Studio"));
		Assert.False(model.IsFree(" "));
		model.Active.Assign(Clean, "Ctrl+Shift+F9");
		model.SaveAs("My <keys>");
		model.Commit(service);

		service = NewService();
		Assert.Equal("My <keys>", service.ActiveScheme);
		Assert.Equal("Ctrl+F9", service.ResolveText(Build, "F8"));
		Assert.Equal("Ctrl+Shift+F9", service.ResolveText(Clean, null));

		// It stays, with its keys, while another one is in use
		model = new KeySchemesModel(Catalog(), service);
		model.Select(KeyBindingSchemes.SharpDevelop);
		model.Commit(service);
		model = new KeySchemesModel(Catalog(), NewService());
		model.Select("My <keys>");
		Assert.Equal("Ctrl+Shift+F9", model.Active.Find(Clean).Gesture);

		Assert.True(model.CanDelete);
		model.Delete();
		Assert.Equal(KeyBindingSchemes.Rider, model.ActiveId);
		model.Commit(service = NewService());
		Assert.DoesNotContain(NewService().Schemes, s => !s.IsBuiltIn);
	}

	[Fact]
	public void AnExportedFileGivesTheSameKeysInAnotherScheme()
	{
		var model = new KeySchemesModel(Catalog(), NewService());
		model.Active.Assign(Clean, "Ctrl+Shift+F9");
		string export = Path.Combine(directory, "export.xml");
		model.Active.Export(export);

		model.Select(KeyBindingSchemes.SharpDevelop);
		model.Active.ApplyImport(model.Active.PreviewImport(KeyBindingsFile.Load(export).Overrides));

		Assert.Equal("Ctrl+Shift+B", model.Active.Find(Build).Gesture);
		Assert.Equal("F9", model.Active.Find(Breakpoint).Gesture);
		Assert.Equal("Ctrl+Shift+F9", model.Active.Find(Clean).Gesture);
	}

	[UIFact]
	public void AKeyOfTheUserComesBeforeTheSameKeyOfTheScheme()
	{
		var service = NewService();
		var owner = new Border();
		Command breakpoint = new(), clean = new(), rename = new();
		service.Register(owner, Breakpoint, "1", "F7", breakpoint, null, null);
		service.Register(owner, "class:ICSharpCode.SharpDevelop.Editor.Commands.RenameSymbolCommand", "2", "Ctrl+R", rename, null, null);
		service.Register(owner, Clean, "3", null, clean, null, null);
		service.SetOverride(Clean, "F9; Ctrl+R");

		var f9 = owner.InputBindings.OfType<InputBinding>().Single(b => ((KeyGesture)b.Gesture).Key == Key.F9);
		f9.Command.Execute(null);
		Assert.Equal((0, 1), (breakpoint.Executed, clean.Executed));
		clean.Can = false;
		f9.Command.Execute(null);
		Assert.Equal((1, 1), (breakpoint.Executed, clean.Executed));
		// The chord Ctrl+R, Ctrl+R of the scheme would swallow the key of the user
		Assert.False(service.TryRunChord(owner, "Ctrl+R", "Ctrl+R", out _));
		service.ResetAll();
		Assert.True(service.TryRunChord(owner, "Ctrl+R", "Ctrl+R", out bool executed) && executed);
	}

	[Fact]
	public void TheEditorLeavesAKeyOfTheSchemeToTheCommandTheUserGaveItTo()
	{
		var service = NewService();
		bool Bulb(Key key) => service.Matches(EditorKeyBindings.QuickActionsKey, EditorKeyBindings.QuickActionsGesture, key, ModifierKeys.Control);

		Assert.True(Bulb(Key.OemPeriod));
		Assert.True(Bulb(Key.T));
		service.SetOverride(Clean, "Ctrl+OemPeriod");
		Assert.False(Bulb(Key.OemPeriod));
		Assert.True(Bulb(Key.T));
	}

	[Theory]
	[InlineData(Key.O, ModifierKeys.Control | ModifierKeys.Alt, true)]
	[InlineData(Key.OemPipe, ModifierKeys.Control | ModifierKeys.Alt, true)]
	[InlineData(Key.F10, ModifierKeys.Control | ModifierKeys.Alt, false)]
	[InlineData(Key.O, ModifierKeys.Control, false)]
	public void OnlyACharacterWithCtrlAndAltCanComeFromAltGr(Key key, ModifierKeys modifiers, bool expected)
		=> Assert.Equal(expected, KeyBindingService.IsCharacterWithAltGr(key, modifiers));

	/// <summary>Polish AltGr+L and AltGr+Z: Windows reports Ctrl+Alt. Everything that looks up a key press: the menus and the editor (gestures), the light bulb and the Forms designer (Matches), the design surfaces and the terminal (ShortcutMatcher).</summary>
	[UIFact]
	public void ACharacterTypedWithAltGrStartsNoCommand()
	{
		const ModifierKeys ctrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
		var service = NewService();
		service.SetOverride(EditorKeyBindings.QuickActionsKey, "Ctrl+Alt+L");
		bool Bulb() => service.Matches(EditorKeyBindings.QuickActionsKey, null, Key.L, ctrlAlt);
		bool Undo() => ICSharpCode.SharpDevelop.Designer.Surface.DesignerShortcuts.Match(Key.Z, ctrlAlt, null) != null;
		var original = KeyBindingService.IsAltGrDown;
		try {
			KeyBindingService.IsAltGrDown = () => false;
			Assert.True(Bulb());
			Assert.True(Undo());
			KeyBindingService.IsAltGrDown = () => true;
			Assert.False(Bulb());
			Assert.False(Undo());
			Assert.True(service.Matches(EditorKeyBindings.DeleteLineKey, "Ctrl+D", Key.L, ModifierKeys.Control | ModifierKeys.Shift));
			// A binding of the editor and of the main window gets the gesture that asks for AltGr itself.
			var gesture = Assert.Single(service.ResolveStrokes(EditorKeyBindings.QuickActionsKey, null));
			Assert.NotEqual(typeof(KeyGesture), gesture.GetType());
			var bindings = new List<InputBinding>();
			var originals = new[] { new KeyBinding(ApplicationCommands.Undo, Key.Z, ModifierKeys.Control) };
			ManagedBindings.Rebuild(bindings, originals, new List<InputBinding>(), _ => "x", _ => true, _ => new[] { gesture });
			Assert.Same(gesture, Assert.Single(bindings).Gesture);
		} finally {
			KeyBindingService.IsAltGrDown = original;
		}
	}

	/// <summary>The schemes against the commands that the add-ins of this build really have.</summary>
	[UITheory]
	[InlineData(KeyBindingSchemes.VisualStudio, false)]
	[InlineData(KeyBindingSchemes.VisualStudio, true)]
	[InlineData(KeyBindingSchemes.Rider, false)]
	[InlineData(KeyBindingSchemes.Rider, true)]
	public void ASchemeFitsTheCommandsOfTheIde(string id, bool onMac)
	{
		var catalog = CatalogOfTheIde();
		var keys = KeyBindingSchemes.KeysOf(id, onMac);

		var wrong = keys.Where(k => k.Value.Length > 0 && KeyboardShortcutsModel.Normalize(k.Value) == null).Select(k => k.Key + " " + k.Value).ToList();
		wrong.AddRange(keys.Keys.Where(k => catalog.All(e => e.Key != k)).Select(k => k + " is no command"));
		var before = Clashes(new KeyboardShortcutsModel(catalog, null));
		var model = new KeyboardShortcutsModel(catalog, null, null, keys);
		wrong.AddRange(Clashes(model).Except(before));
		wrong.AddRange(keys.Where(k => model.Find(k.Key) != null && !model.Check(k.Key, k.Value).IsValid).Select(k => k.Key + ": " + model.Check(k.Key, k.Value).Error));
		// A key that does nothing before a context menu or a pad was opened
		wrong.AddRange(keys.Where(k => k.Value.Length > 0 && k.Key != ViewCode && model.Find(k.Key) is { } row && !WorksAtAnyTime(row)).Select(k => k.Key + " has no key before its menu was opened"));
		if (onMac)
			wrong.AddRange(model.Rows.Where(r => r.Gesture != null && !r.IsRouted && TakenByMacOS.Any(taken => KeyboardShortcutsModel.Overlap(r.Gesture, taken))).Select(r => r.Key + ": macOS takes " + r.Gesture));
		// Option with such a key types a character there.
		if (onMac)
			wrong.AddRange(keys.Where(k => ShortcutGesture.TryParseList(k.Value, out var all) && all.Any(g => (g.First.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.Alt && KeyBindingService.IsCharacterWithAltGr(g.First.Key, ModifierKeys.Control | ModifierKeys.Alt)))
				.Select(k => k.Key + " types a character on macOS: " + k.Value));
		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	/// <summary>The Forms designer matches this one itself.</summary>
	const string ViewCode = "class:ICSharpCode.FormsDesigner.Commands.ViewCode";

	static bool WorksAtAnyTime(ShortcutRow row) => row.Scope is KeyboardShortcutsModel.WorkbenchScope or EditorKeyBindings.Scope
		|| row.Locations.Any(l => l.StartsWith("/SharpDevelop/Workbench/") || l.StartsWith("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/Add") || l.StartsWith("/SharpDevelop/ViewContent/TextEditor/ContextMenu") || l.StartsWith("/SharpDevelop/ViewContent/AvalonEdit/ContextMenu"));

	/// <summary>
	/// Hide, Hide Others, Quit, Log Out, Minimize (all), VoiceOver, accessibility panel, Dock, screenshots. Not here: Cmd+Tab, Cmd+ and Cmd+Space, whose commands are
	/// reached with the Control key, as in other programs on macOS.
	/// </summary>
	static readonly string[] TakenByMacOS = {
		"Ctrl+H", "Ctrl+Alt+H", "Ctrl+Q", "Ctrl+Shift+Q", "Ctrl+M", "Ctrl+Alt+M", "Ctrl+F5", "Ctrl+Alt+F5", "Ctrl+Alt+D", "Ctrl+Shift+D3", "Ctrl+Shift+D4", "Ctrl+Shift+D5"
	};

	/// <summary>The editor runs its built-in commands before the main window sees the key.</summary>
	[UITheory]
	[InlineData(KeyBindingSchemes.VisualStudio)]
	[InlineData(KeyBindingSchemes.Rider)]
	public void NoKeyOfASchemeRunsAnotherCommandInTheEditor(string id)
	{
		var service = NewService();
		service.ReplaceSchemes(id, new[] { new KeyBindingScheme(id) });
		KeyBindingService.SetDefault(service);
		try {
			var editor = new ICSharpCode.AvalonEdit.TextEditor();
			EditorKeyBindings.Attach(editor.TextArea);
			ICSharpCode.AvalonEdit.Search.SearchPanel.Install(editor.TextArea);
			var builtIn = editor.TextArea.CommandBindings.Cast<CommandBinding>().Select(b => b.Command).OfType<RoutedCommand>()
				.Where(c => c != ICSharpCode.AvalonEdit.AvalonEditCommands.DeleteLine && c != ICSharpCode.AvalonEdit.AvalonEditCommands.IndentSelection)
				.SelectMany(c => c.InputGestures.OfType<KeyGesture>().Select(g => (c.Name, Gesture: g))).ToList();
			Assert.NotEmpty(builtIn);
			Assert.Empty(from key in KeyBindingSchemes.KeysOf(id) where key.Value.Length > 0 from b in builtIn
			             where KeyboardShortcutsModel.Overlap(key.Value, new KeyGestureConverter().ConvertToInvariantString(b.Gesture)) select key.Key + " and " + b.Name);

			var deleteLine = ICSharpCode.AvalonEdit.AvalonEditCommands.DeleteLine.InputGestures;
			Assert.DoesNotContain(deleteLine.OfType<KeyGesture>(), g => g.Key == Key.D);
			Assert.Equal(id == KeyBindingSchemes.VisualStudio ? 1 : 0, deleteLine.Count);
			Assert.Equal(id == KeyBindingSchemes.VisualStudio ? 1 : 0, ICSharpCode.AvalonEdit.AvalonEditCommands.IndentSelection.InputGestures.OfType<KeyGesture>().Count(g => g.Modifiers == ModifierKeys.Control));
			service.ReplaceSchemes(KeyBindingSchemes.SharpDevelop, new[] { new KeyBindingScheme(KeyBindingSchemes.SharpDevelop) });
			EditorKeyBindings.Attach(new ICSharpCode.AvalonEdit.TextEditor().TextArea);
			Assert.Equal(Key.D, Assert.IsType<KeyGesture>(Assert.Single(deleteLine.Cast<InputGesture>())).Key);
		} finally {
			KeyBindingService.SetDefault(null);
		}
	}

	/// <summary>Who chooses SharpDevelop gets exactly the keys of version 6.0.0.</summary>
	[UIFact]
	public void TheSchemeSharpDevelopHasTheKeysOfVersion6()
	{
		var model = new KeyboardShortcutsModel(CatalogOfTheIde(), null, null, KeyBindingSchemes.KeysOf(KeyBindingSchemes.SharpDevelop));

		var wrong = KeysOfVersion6.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ', 2))
			.Where(key => model.Find(key[0])?.Gesture != KeyboardShortcutsModel.Normalize(key[1])).Select(key => key[0] + ": " + model.Find(key[0])?.Gesture + " instead of " + key[1]);
		Assert.Empty(wrong);
	}

	const string KeysOfVersion6 = @"
		class:CSharpBinding.SendToCSharpInteractiveCommand Alt|Enter
		class:Debugger.AddIn.AddWatchExpressionCommand Control|F7
		class:Debugger.AddIn.ForceRunToCursorCommand Control|Alt|F10
		class:Debugger.AddIn.QuickWatchCommand Shift|F9
		class:Debugger.AddIn.ReattachToProcessCommand Shift|Alt|P
		class:Debugger.AddIn.RestartDebuggerCommand Control|Shift|F5
		class:Debugger.AddIn.RunToCursorCommand Control|F10
		class:Debugger.AddIn.Service.StepIntoSpecificCommand Shift|Alt|F11
		class:FSharpBinding.SendToFSharpInteractiveCommand Alt|Enter
		class:FSharpBinding.ShowFSharpInteractiveCommand Control|Alt|F
		class:ICSharpCode.AvalonEdit.AddIn.Commands.ShowDefinitionsOnly Control|Shift|P
		class:ICSharpCode.AvalonEdit.AddIn.Commands.SurroundWithCommand Control|J
		class:ICSharpCode.AvalonEdit.AddIn.Commands.ToggleAllFoldings Control|Shift|L
		class:ICSharpCode.AvalonEdit.AddIn.Commands.ToggleFolding Control|Shift|M
		class:ICSharpCode.AvalonEdit.AddIn.ContextActions.ClipboardRing Control|Shift|V
		class:ICSharpCode.AvalonEdit.AddIn.ContextActions.FindBaseClassesOrMembers Shift|F6; Control|F6
		class:ICSharpCode.AvalonEdit.AddIn.ContextActions.FindDerivedClassesOrOverrides F6
		class:ICSharpCode.SharpDevelop.Commands.CloseFile Control|F4
		class:ICSharpCode.SharpDevelop.Commands.CopyProjectBrowserItemCommand Control|C
		class:ICSharpCode.SharpDevelop.Commands.CreateNewFile Control|N
		class:ICSharpCode.SharpDevelop.Commands.CutProjectBrowserItemCommand Control|X
		class:ICSharpCode.SharpDevelop.Commands.DeleteProjectBrowserItemCommand Delete
		class:ICSharpCode.SharpDevelop.Commands.KeepTabOpen Control|Alt|Home
		class:ICSharpCode.SharpDevelop.Commands.OpenFile Control|O
		class:ICSharpCode.SharpDevelop.Commands.PasteProjectBrowserItemCommand Control|V
		class:ICSharpCode.SharpDevelop.Commands.ReloadFile Control|Shift|U
		class:ICSharpCode.SharpDevelop.Commands.RenameProjectBrowserItemCommand F2
		class:ICSharpCode.SharpDevelop.Commands.SaveAllFiles Control|Shift|S
		class:ICSharpCode.SharpDevelop.Commands.SaveFile Control|S
		class:ICSharpCode.SharpDevelop.Commands.SelectNextWindow Control|Tab
		class:ICSharpCode.SharpDevelop.Commands.SelectPrevWindow Control|Shift|Tab
		class:ICSharpCode.SharpDevelop.Editor.Bookmarks.NextBookmark Control|OemPeriod
		class:ICSharpCode.SharpDevelop.Editor.Bookmarks.PrevBookmark Control|OemComma
		class:ICSharpCode.SharpDevelop.Editor.Bookmarks.ToggleBookmark Control|M
		class:ICSharpCode.SharpDevelop.Editor.Commands.CommentRegion Control|OemQuestion
		class:ICSharpCode.SharpDevelop.Editor.Commands.FindReferencesCommand F12
		class:ICSharpCode.SharpDevelop.Editor.Commands.GoToDefinition Control|Return
		class:ICSharpCode.SharpDevelop.Editor.Commands.GoToImplementationCommand Control|F12
		class:ICSharpCode.SharpDevelop.Editor.Commands.GotoLineNumber Control|G
		class:ICSharpCode.SharpDevelop.Editor.Commands.GoToMatchingBrace Control|B
		class:ICSharpCode.SharpDevelop.Editor.Commands.IndentSelection Control|I
		class:ICSharpCode.SharpDevelop.Editor.Commands.InsertGuidCommand Control|Shift|G
		class:ICSharpCode.SharpDevelop.Editor.Commands.ReformatSelection Control|Shift|I
		class:ICSharpCode.SharpDevelop.Editor.Commands.RenameSymbolCommand Control|R
		class:ICSharpCode.SharpDevelop.Project.Commands.AbortBuild Pause
		class:ICSharpCode.SharpDevelop.Project.Commands.Build F8
		class:ICSharpCode.SharpDevelop.Project.Commands.BuildProject F9
		class:ICSharpCode.SharpDevelop.Project.Commands.CloseSolution Control|Shift|F4
		class:ICSharpCode.SharpDevelop.Project.Commands.ContinueDebuggingCommand F5
		class:ICSharpCode.SharpDevelop.Project.Commands.CreateNewSolution Control|Shift|N
		class:ICSharpCode.SharpDevelop.Project.Commands.ExecuteLastBuild Control|Shift|F5
		class:ICSharpCode.SharpDevelop.Project.Commands.ExecuteWithoutDebugger Control|F5
		class:ICSharpCode.SharpDevelop.Project.Commands.LoadSolution Control|Shift|O
		class:ICSharpCode.SharpDevelop.Project.Commands.Rebuild Alt|F8
		class:ICSharpCode.SharpDevelop.Project.Commands.RebuildProject Alt|F9
		class:ICSharpCode.SharpDevelop.Project.Commands.StartDebuggingCommand F5
		class:ICSharpCode.SharpDevelop.Project.Commands.StepDebuggingCommand F10
		class:ICSharpCode.SharpDevelop.Project.Commands.StepIntoDebuggingCommand F11
		class:ICSharpCode.SharpDevelop.Project.Commands.StepOutDebuggingCommand Shift|F11
		class:ICSharpCode.SharpDevelop.Project.Commands.StopDebuggingCommand Shift|F5
		class:ICSharpCode.SharpDevelop.Project.Commands.ToggleBreakpointCommand F7
		class:ICSharpCode.XmlEditor.CopyXmlTreeNode Control|C
		class:ICSharpCode.XmlEditor.CutXmlTreeNode Control|X
		class:ICSharpCode.XmlEditor.PasteXmlTreeNode Control|V
		class:ICSharpCode.XmlEditor.RunXslTransformCommand Control|Shift|T
		class:OpenDevelop.Terminal.NewTerminalFromMenuCommand Control|Shift|OemTilde
		class:OpenDevelop.Terminal.ShowTerminalCommand Control|OemTilde
		class:SearchAndReplace.Find Control|Shift|F
		class:SearchAndReplace.FindNext F3
		class:SearchAndReplace.Replace Control|H
		pad:PropertyPad F4
		";

	[Fact]
	public void ATextNamesTheKeyOfTheSchemeInUse()
	{
		var service = NewService();
		var provider = new ShortcutTagProvider(service);

		Assert.Equal("Ctrl+Shift+B", provider.ProvideString("Build", null));
		Assert.Equal("F9", provider.ProvideString("Breakpoint", null));
		service.ReplaceSchemes(KeyBindingSchemes.Rider, new[] { new KeyBindingScheme(KeyBindingSchemes.Rider) });
		Assert.Equal("Ctrl+F9", provider.ProvideString("Build", null));
		Assert.Null(provider.ProvideString("Unknown", null));
	}

	static IReadOnlyList<CommandCatalogEntry> CatalogOfTheIde()
	{
		string addIns = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "AddIns");
		Assert.SkipUnless(Directory.Exists(addIns), "The add-ins are not built.");
		var tree = new AddInTreeImpl(null);
		var loaded = Directory.EnumerateFiles(addIns, "*.addin", SearchOption.AllDirectories).Where(f => !f.Contains("net10")).Select(f => {
			var addIn = AddIn.Load(tree, f);
			addIn.Enabled = true;
			return addIn;
		}).ToList();
		return CommandCatalog.Build(loaded, EditorKeyBindings.Describe().ToList());
	}

	/// <summary>Commands that cannot both have their key: in one scope, or in the main window and the editor, which sees the key first.</summary>
	static List<string> Clashes(KeyboardShortcutsModel model)
	{
		bool MainWindowOrEditor(ShortcutRow r) => r.Scope is KeyboardShortcutsModel.WorkbenchScope or EditorKeyBindings.Scope || r.Scope.StartsWith("/SharpDevelop/ViewContent/");
		var rows = model.Rows.Where(r => r.Gesture != null).ToList();
		return (from a in rows from b in rows
		        where string.CompareOrdinal(a.Key, b.Key) < 0 && (a.Scope == b.Scope || MainWindowOrEditor(a) && MainWindowOrEditor(b)) && KeyboardShortcutsModel.Overlap(a.Gesture, b.Gesture)
		        select a.Key + " and " + b.Key).ToList();
	}
}
