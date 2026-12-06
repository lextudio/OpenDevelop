using System;
using ICSharpCode.AvalonEdit.AddIn.Commands;
using ICSharpCode.AvalonEdit.AddIn.ContextActions;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.AddIn.Snippets;
using ICSharpCode.AvalonEdit.AddIn.XmlDoc;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// The text editor, written against OpenDevelop.Extensibility. It runs in the IDE's process. Its TextMate grammar
	/// registrations and snippet element providers are its own and listed in code (<see cref="TextMateGrammarService"/>,
	/// <see cref="Snippets.SnippetManager"/>); no other extension adds to them.
	/// </summary>
	[Contribution]
	public sealed class AvalonEditExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			// The id other add-ins import this add-in's assembly by (ICSharpCode.AvalonEdit/ICSharpCode.AvalonEdit.AddIn.dll).
			Metadata = new ExtensionMetadata("ICSharpCode.AvalonEdit", new Version(1, 0), "Daniel Grunwald", "AvalonEdit AddIn",
				"The main text editor for SharpDevelop"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The legacy <c>WindowActive activewindow="ITextEditor"</c> condition.</summary>
		static ActivationConstraint EditorActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.TextEditorActive, "^true$");

		/// <summary>The commands that act on a type or member: a context menu opened on one, or the caret on one.</summary>
		static ActivationConstraint TypeOrMember { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.SymbolKindAtCaret, "^(type|member)$");

		static CommandPlacement FoldingMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.EditMenu, "Folding",
			"${res:XML.MainMenu.EditMenu.FoldingMenu}", insertAfter: "Format");

		/// <summary>The Edit &gt; Format items come before the IDE's last separator there.</summary>
		const string FormatTail = "Separator4";

		// The ids Text and TextWithEncoding are the ones other bindings name (insertbefore="Text").
		[Contribution]
		public static HostContribution TextBinding { get; } = HostContribution.DisplayBinding(typeof(AvalonEditDisplayBinding), ".*", secondary: false,
			title: "${res:Gui.ProjectBrowser.OpenWith.Bindings.TextEditor}", id: "Text");
		[Contribution]
		public static HostContribution TextWithEncodingBinding { get; } = HostContribution.DisplayBinding(typeof(ChooseEncodingDisplayBinding), ".*",
			secondary: false, title: "${res:Gui.ProjectBrowser.OpenWith.Bindings.TextEditorWithEncoding}", insertBefore: "ShellExecute",
			id: "TextWithEncoding");

		[Contribution]
		public static HostContribution EditorControlService { get; } = HostContribution.ServiceContract(typeof(IEditorControlService),
			typeof(AvalonEditorControlService));

		[Contribution]
		public static HostContribution TextMarkerToolTips { get; } = HostContribution.TextEditorToolTipProvider(typeof(TextMarkerToolTipProvider),
			insertAfter: "DefaultDebuggerToolTips");
		[Contribution]
		public static HostContribution XmlDocToolTips { get; } = HostContribution.TextEditorToolTipProvider(typeof(XmlDocTooltipProvider),
			insertAfter: "DefaultDebuggerToolTips");

		// File
		[Contribution]
		public static HostContribution SaveWithEncoding { get; } = HostContribution.MenuCommand(typeof(SaveFileWithEncoding),
			"${res:XML.MainMenu.FileMenu.SaveWithEncoding}", CommandPlacement.KnownPlacements.FileMenu, enabledWhen: EditorActive,
			insertAfter: "SaveAs", insertBefore: "SaveAll");

		// Edit > Insert
		[Contribution]
		public static HostContribution ClipboardRingItem { get; } = HostContribution.MenuCommand(typeof(ClipboardRing),
			"${res:SharpDevelop.Refactoring.ClipboardRingCommand}", CommandPlacement.KnownPlacements.EditInsertMenu, separatorBefore: true, enabledWhen: EditorActive,
			shortcut: new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "V"));

		// Edit > Format
		[Contribution]
		public static HostContribution RemoveLeadingWs { get; } = Format(nameof(AvalonEditCommands.RemoveLeadingWhitespace),
			"${res:XML.MainMenu.EditMenu.FormatMenu.RlWs}", 10);
		[Contribution]
		public static HostContribution RemoveTrailingWs { get; } = Format(nameof(AvalonEditCommands.RemoveTrailingWhitespace),
			"${res:XML.MainMenu.EditMenu.FormatMenu.RtWs}", 20);
		[Contribution]
		public static HostContribution ShowEditorConfig { get; } = HostContribution.MenuCommand(typeof(ShowEditorConfigSettings),
			"EditorConfig: Show Effective Settings", CommandPlacement.KnownPlacements.EditFormatMenu, order: 30, enabledWhen: EditorActive,
			insertBefore: FormatTail);
		[Contribution]
		public static HostContribution ReloadEditorConfigItem { get; } = HostContribution.MenuCommand(typeof(ReloadEditorConfig),
			"EditorConfig: Reload", CommandPlacement.KnownPlacements.EditFormatMenu, order: 40, enabledWhen: EditorActive, insertBefore: FormatTail);
		[Contribution]
		public static HostContribution UpperCase { get; } = Format(nameof(AvalonEditCommands.ConvertToUppercase),
			"${res:XML.MainMenu.EditMenu.FormatMenu.UpperCase}", 50, separatorBefore: true, icon: "Icons.16x16.LowerToUpperCase");
		[Contribution]
		public static HostContribution LowerCase { get; } = Format(nameof(AvalonEditCommands.ConvertToLowercase),
			"${res:XML.MainMenu.EditMenu.FormatMenu.LowerCase}", 60, icon: "Icons.16x16.UpperToLowerCase");
		[Contribution]
		public static HostContribution Capitalize { get; } = Format(nameof(AvalonEditCommands.ConvertToTitleCase),
			"${res:XML.MainMenu.EditMenu.FormatMenu.Capitalize}", 70);
		[Contribution]
		public static HostContribution InvertCase { get; } = Format(nameof(AvalonEditCommands.InvertCase),
			"${res:XML.MainMenu.EditMenu.FormatMenu.InvertCase}", 80);
		[Contribution]
		public static HostContribution SortSelection { get; } = HostContribution.MenuCommand(typeof(SortSelectionCommand),
			"${res:XML.MainMenu.EditMenu.FormatMenu.SortLines}", CommandPlacement.KnownPlacements.EditFormatMenu, order: 90, separatorBefore: true,
			enabledWhen: EditorActive, insertBefore: FormatTail);
		[Contribution]
		public static HostContribution Tabs2Spaces { get; } = Format(nameof(AvalonEditCommands.ConvertTabsToSpaces),
			"${res:XML.MainMenu.EditMenu.FormatMenu.Tab2Space}", 100, separatorBefore: true);
		[Contribution]
		public static HostContribution Spaces2Tabs { get; } = Format(nameof(AvalonEditCommands.ConvertSpacesToTabs),
			"${res:XML.MainMenu.EditMenu.FormatMenu.Space2Tab}", 110);
		[Contribution]
		public static HostContribution LeadingTabs2Spaces { get; } = Format(nameof(AvalonEditCommands.ConvertLeadingTabsToSpaces),
			"${res:XML.MainMenu.EditMenu.FormatMenu.LdTab2Space}", 120);
		[Contribution]
		public static HostContribution LeadingSpaces2Tabs { get; } = Format(nameof(AvalonEditCommands.ConvertLeadingSpacesToTabs),
			"${res:XML.MainMenu.EditMenu.FormatMenu.LdSpace2Tab}", 130);
		[Contribution]
		public static HostContribution SurroundWith { get; } = HostContribution.MenuCommand(typeof(SurroundWithCommand),
			"${res:Edit.Format.SurroundWith}", CommandPlacement.KnownPlacements.EditFormatMenu, order: 140, separatorBefore: true,
			enabledWhen: EditorActive, insertBefore: FormatTail, shortcut: new CommandShortcut(ModifierKey.Control, "J"));

		static HostContribution Format(string command, string label, int order, bool separatorBefore = false, string icon = null)
			=> HostContribution.RoutedCommandItem(typeof(AvalonEditCommands), command, label, CommandPlacement.KnownPlacements.EditFormatMenu,
				icon: icon, separatorBefore: separatorBefore, order: order, enabledWhen: EditorActive, insertBefore: FormatTail);

		// Edit > Folding
		[Contribution]
		public static HostContribution ToggleFoldingItem { get; } = HostContribution.MenuCommand(typeof(ToggleFolding),
			"${res:XML.MainMenu.EditMenu.FoldingMenu.ToggleFolding}", FoldingMenu, order: 10, enabledWhen: EditorActive,
			shortcut: new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "M"));
		[Contribution]
		public static HostContribution ToggleAllFoldingsItem { get; } = HostContribution.MenuCommand(typeof(ToggleAllFoldings),
			"${res:XML.MainMenu.EditMenu.FoldingMenu.ToggleAllFoldings}", FoldingMenu, order: 20, enabledWhen: EditorActive,
			shortcut: new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "L"));
		[Contribution]
		public static HostContribution ShowDefinitionsOnlyItem { get; } = HostContribution.MenuCommand(typeof(ShowDefinitionsOnly),
			"${res:XML.MainMenu.EditMenu.FoldingMenu.ShowDefinitions}", FoldingMenu, order: 30, enabledWhen: EditorActive,
			shortcut: new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "P"));

		// Search, and the same commands on a type or member's context menu.
		[Contribution]
		public static HostContribution FindDerived { get; } = HostContribution.MenuCommand(typeof(FindDerivedClassesOrOverrides),
			"${res:SharpDevelop.Refactoring.FindDerivedClassesOrOverridesCommand}", CommandPlacement.KnownPlacements.SearchMenu, icon: "Icons.16x16.Class",
			order: 10, insertAfter: "FindReferences", shortcut: new CommandShortcut(ModifierKey.None, "F6"));
		[Contribution]
		public static HostContribution FindBase { get; } = HostContribution.MenuCommand(typeof(FindBaseClassesOrMembers),
			"${res:SharpDevelop.Refactoring.FindBaseClassesOrMembersCommand}", CommandPlacement.KnownPlacements.SearchMenu, icon: "Icons.16x16.Interface",
			order: 20, insertAfter: typeof(FindDerivedClassesOrOverrides).FullName, shortcut: new CommandShortcut(ModifierKey.Control, "F6"));
		[Contribution]
		public static HostContribution EntityFindDerived { get; } = HostContribution.MenuCommand(typeof(FindDerivedClassesOrOverrides),
			"${res:SharpDevelop.Refactoring.FindDerivedClassesOrOverridesCommand}", CommandPlacement.KnownPlacements.EntityContextMenu,
			icon: "Icons.16x16.Class", order: 10, insertAfter: "FindReferences", visibleWhen: TypeOrMember);
		[Contribution]
		public static HostContribution EntityFindBase { get; } = HostContribution.MenuCommand(typeof(FindBaseClassesOrMembers),
			"${res:SharpDevelop.Refactoring.FindBaseClassesOrMembersCommand}", CommandPlacement.KnownPlacements.EntityContextMenu,
			icon: "Icons.16x16.Interface", order: 20, insertAfter: typeof(FindDerivedClassesOrOverrides).FullName, visibleWhen: TypeOrMember);

		// Tools > Options. The generator lists a node's pages by property name, hence the numbered names.
		[Contribution]
		public static HostContribution CodeTemplates { get; } = HostContribution.OptionsPanel(typeof(SnippetOptionPanel),
			"${res:Dialog.Options.CodeTemplatesText}", OptionsCategory.Coding);
		[Contribution]
		public static HostContribution TextEditorPage1General { get; } = HostContribution.OptionsPanel(typeof(GeneralEditorOptions),
			"${res:Dialog.Options.IDEOptions.General}", OptionsCategory.TextEditor);
		[Contribution]
		public static HostContribution TextEditorPage2Markers { get; } = HostContribution.OptionsPanel(typeof(TextViewOptions),
			"${res:Dialog.Options.IDEOptions.TextEditor.Markers.PanelName}", OptionsCategory.TextEditor);
		[Contribution]
		public static HostContribution TextEditorPage3Behavior { get; } = HostContribution.OptionsPanel(typeof(BehaviorOptions),
			"${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.PanelName}", OptionsCategory.TextEditor);
		[Contribution]
		public static HostContribution TextEditorPage4SyntaxTheme { get; } = HostContribution.OptionsPanel(typeof(SyntaxThemeOptions),
			"${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.PanelName}", OptionsCategory.TextEditor);
		[Contribution]
		public static HostContribution TextEditorPage5Highlighting { get; } = HostContribution.OptionsPanel(typeof(HighlightingOptions),
			"${res:Dialog.Options.TextEditorOptions.EditHighlighting.Title}", OptionsCategory.TextEditor);
	}
}
