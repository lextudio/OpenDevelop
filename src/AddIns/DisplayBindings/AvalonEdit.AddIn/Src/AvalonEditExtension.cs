using System;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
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
		internal static ActivationConstraint EditorActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.TextEditorActive, "^true$");

		/// <summary>The commands that act on a type or member: a context menu opened on one, or the caret on one.</summary>
		internal static ActivationConstraint TypeOrMember { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.SymbolKindAtCaret, "^(type|member)$");

		internal static CommandPlacement FoldingMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.EditMenu, "Folding",
			"${res:XML.MainMenu.EditMenu.FoldingMenu}", insertAfter: "Format");

		/// <summary>Runs a command's work on the IDE's main thread, where the editors live.</summary>
		internal static Task OnMainThread(Action action) => SD.MainThread.InvokeAsync(action);

		/// <summary>The Edit &gt; Format items come before the IDE's last separator there.</summary>
		internal const string FormatTail = "Separator4";

		// The ids Text and TextWithEncoding are the ones other bindings name (insertbefore="Text").
		[Contribution]
		public static HostContribution TextBinding { get; } = HostContribution.DisplayBinding(typeof(AvalonEditDisplayBinding), ".*", secondary: false,
			title: "${res:Gui.ProjectBrowser.OpenWith.Bindings.TextEditor}", id: "Text");
		[Contribution]
		public static HostContribution TextWithEncodingBinding { get; } = HostContribution.DisplayBinding(typeof(ChooseEncodingDisplayBinding), ".*",
			secondary: false, title: "${res:Gui.ProjectBrowser.OpenWith.Bindings.TextEditorWithEncoding}", insertBefore: "ShellExecute",
			id: "TextWithEncoding");

		[Contribution]
		public static BrokeredServiceConfiguration EditorControlService { get; } = new(typeof(IEditorControlService),
			typeof(AvalonEditorControlService));

		[Contribution]
		public static HostContribution TextMarkerToolTips { get; } = HostContribution.TextEditorToolTipProvider(typeof(TextMarkerToolTipProvider),
			insertAfter: "DefaultDebuggerToolTips");
		[Contribution]
		public static HostContribution XmlDocToolTips { get; } = HostContribution.TextEditorToolTipProvider(typeof(XmlDocTooltipProvider),
			insertAfter: "DefaultDebuggerToolTips");

		// The menu commands (File > Save With Encoding, Edit > Insert, Edit > Format, Edit > Folding, Search and the
		// entity context menu) are [Contribution] Command classes in Commands/ and ContextActions/. These are AvalonEdit's
		// routed Edit > Format commands.
		[Contribution]
		public static HostContribution RemoveLeadingWs { get; } = Format(nameof(AvalonEditCommands.RemoveLeadingWhitespace),
			"${res:XML.MainMenu.EditMenu.FormatMenu.RlWs}", 10);
		[Contribution]
		public static HostContribution RemoveTrailingWs { get; } = Format(nameof(AvalonEditCommands.RemoveTrailingWhitespace),
			"${res:XML.MainMenu.EditMenu.FormatMenu.RtWs}", 20);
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

		static HostContribution Format(string command, string label, int order, bool separatorBefore = false, string icon = null)
			=> HostContribution.RoutedCommandItem(typeof(AvalonEditCommands), command, label, CommandPlacement.KnownPlacements.EditFormatMenu,
				icon: icon, separatorBefore: separatorBefore, order: order, enabledWhen: EditorActive, insertBefore: FormatTail);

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
