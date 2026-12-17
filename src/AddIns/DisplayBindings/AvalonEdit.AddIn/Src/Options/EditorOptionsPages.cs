using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.AddIn.Snippets;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.AvalonEdit.AddIn.Options
{
	/// <summary>Tools &gt; Options &gt; Text Editor &gt; General.</summary>
	[Contribution]
	public sealed class EditorGeneralOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Dialog.Options.IDEOptions.General}") { ParentCategory = KnownSettingCategories.TextEditor, Order = 1 };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => {
				var panel = new GeneralEditorOptions();
				panel.LoadOptions();
				return panel;
			}, panel => panel.SaveOptions(), cancellationToken);
	}

	/// <summary>Tools &gt; Options &gt; Text Editor &gt; Markers.</summary>
	[Contribution]
	public sealed class EditorMarkerOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("editorMarkers",
			"${res:Dialog.Options.IDEOptions.TextEditor.Markers.PanelName}", KnownSettingCategories.TextEditor, new ExternalSetting[] {
				InProcessSettings.Boolean("showSpaces", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.SpacesCheckBox}", () => Options.ShowSpaces, value => Options.ShowSpaces = value),
				InProcessSettings.Boolean("showTabs", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.TabsCheckBox}", () => Options.ShowTabs, value => Options.ShowTabs = value),
				InProcessSettings.Boolean("showEndOfLine", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.EOLMarkersCheckBox}", () => Options.ShowEndOfLine, value => Options.ShowEndOfLine = value),
				InProcessSettings.Boolean("underlineErrors", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.UnderLineErrorsCheckBox}", () => Options.UnderlineErrors, value => Options.UnderlineErrors = value),
				InProcessSettings.Boolean("highlightBrackets", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.HighlightBracketCheckBox}", () => Options.HighlightBrackets, value => Options.HighlightBrackets = value),
				InProcessSettings.Boolean("highlightCurrentLine", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.HighlightCurrentLineCheckBox}", () => Options.HighlightCurrentLine, value => Options.HighlightCurrentLine = value),
				InProcessSettings.Boolean("highlightSymbol", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.HighlightSymbolCheckBox}", () => Options.HighlightSymbol, value => Options.HighlightSymbol = value),
				InProcessSettings.Boolean("showInlayHints", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.InlayHintsCheckBox}", () => Options.ShowInlayHints, value => Options.ShowInlayHints = value),
				InProcessSettings.Boolean("enableAnimations", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.EnableAnimationsCheckBox}", () => Options.EnableAnimations, value => Options.EnableAnimations = value),
				InProcessSettings.Boolean("showColumnRuler", "${res:Dialog.Options.IDEOptions.TextEditor.Markers.VerticalRulerCheckBox}", () => Options.ShowColumnRuler, value => Options.ShowColumnRuler = value),
				new ExternalSetting.Integer("columnRulerPosition", "Column ruler position") {
					Minimum = 1, Maximum = 999, EnabledWhen = SettingRule.Equal("showColumnRuler", true),
				}.BoundTo(() => Options.ColumnRulerPosition, value => Options.ColumnRulerPosition = value),
			}) { Order = 2 };

		static CodeEditorOptions Options => CodeEditorOptions.Instance;
	}

	/// <summary>Tools &gt; Options &gt; Text Editor &gt; Behavior.</summary>
	[Contribution]
	public sealed class EditorBehaviorOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("editorBehavior",
			"${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.PanelName}", KnownSettingCategories.TextEditor, new ExternalSetting[] {
				new ExternalSetting.Category("tabs", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.TabsGroupBox}", new ExternalSetting[] {
					new ExternalSetting.Integer("indentationSize", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.IndentLabel}") {
						Minimum = 1, Maximum = 16,
						Description = "A matching .editorconfig file overrides the indent size and the tabs setting below for that file. Use EditorConfig: Show Effective Settings in the Edit > Format menu to see which file applies.",
					}.BoundTo(() => Options.IndentationSize, value => Options.IndentationSize = value),
					InProcessSettings.Boolean("convertTabsToSpaces", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.ConvertTabsToSpacesCheckBox}", () => Options.ConvertTabsToSpaces, value => Options.ConvertTabsToSpaces = value),
					InProcessSettings.Boolean("useSmartIndentation", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.UseSmartIndent}", () => Options.UseSmartIndentation, value => Options.UseSmartIndentation = value),
				}),
				new ExternalSetting.Category("behavior", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.BehaviourGroupBox}", new ExternalSetting[] {
					InProcessSettings.Boolean("mouseWheelZoom", "${res:Dialog.Options.IDEOptions.TextEditor.General.MouseWheelZoomCheckBoxCheckBox}", () => Options.MouseWheelZoom, value => Options.MouseWheelZoom = value),
					InProcessSettings.Boolean("hideCursorWhileTyping", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.HideMouseCheckBox}", () => Options.HideCursorWhileTyping, value => Options.HideCursorWhileTyping = value),
					InProcessSettings.Boolean("cutCopyWholeLine", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.CutCopyWholeLine}", () => Options.CutCopyWholeLine, value => Options.CutCopyWholeLine = value),
					InProcessSettings.Boolean("enableVirtualSpace", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.EnableVirtualSpace}", () => Options.EnableVirtualSpace, value => Options.EnableVirtualSpace = value),
					InProcessSettings.Boolean("ctrlClickGoToDefinition", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.CtrlClickGotoDefinition}", () => Options.CtrlClickGoToDefinition, value => Options.CtrlClickGoToDefinition = value),
					InProcessSettings.Boolean("autoInsertBlockEnd", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.CurlyBracketCheckBox}", () => Options.AutoInsertBlockEnd, value => Options.AutoInsertBlockEnd = value),
					InProcessSettings.Boolean("middleClickPastesSelection", "Paste the selected text with a middle click (Linux)",
						() => Options.MiddleClickPastesSelection, value => Options.MiddleClickPastesSelection = value),
				}),
				new ExternalSetting.Category("saving", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.SavingGroupBox}", new ExternalSetting[] {
					InProcessSettings.Boolean("formatOnSave", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.FormatOnSave}", () => DocumentFormatter.FormatOnSave, value => DocumentFormatter.FormatOnSave = value),
					InProcessSettings.Boolean("organizeImportsOnSave", "${res:Dialog.Options.IDEOptions.TextEditor.Behaviour.OrganizeImportsOnSave}", () => DocumentFormatter.OrganizeImportsOnSave, value => DocumentFormatter.OrganizeImportsOnSave = value),
				}),
			}) { Order = 3 };

		static CodeEditorOptions Options => CodeEditorOptions.Instance;
	}

	/// <summary>Tools &gt; Options &gt; Text Editor &gt; Syntax Theme: the TextMate theme of the light and the dark IDE appearance.</summary>
	[Contribution]
	public sealed class EditorThemeOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("editorTheme",
			"${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.PanelName}", KnownSettingCategories.TextEditor, new ExternalSetting[] {
				InProcessSettings.Choice("lightTheme", "${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.LightTheme}", () => Entries(dark: false),
					() => Selected(Options.LightSyntaxTheme, dark: false), value => Options.LightSyntaxTheme = value),
				Described(InProcessSettings.Choice("darkTheme", "${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.DarkTheme}", () => Entries(dark: true),
					() => Selected(Options.DarkSyntaxTheme, dark: true), value => Options.DarkSyntaxTheme = value),
					"${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.Description}"),
			}) { Order = 4 };

		static CodeEditorOptions Options => CodeEditorOptions.Instance;

		// Built-in themes, then the user's custom ones ("<name> (custom)", stored as custom:<id>), read when the page opens
		// (InProcessSettings.Choice) because custom themes come and go after the manifest is built.
		static EnumSettingEntry[] Entries(bool dark) => TextMateThemes.Entries(dark).Select(e => new EnumSettingEntry(e.Value, e.Label)).ToArray();

		static ExternalSetting.Enum Described(ExternalSetting.Enum setting, string description)
		{
			setting.Description = description;
			return setting;
		}

		static string Selected(string value, bool dark)
			=> TextMateThemes.Entries(dark).Any(e => e.Value == value) ? value : dark ? TextMateThemes.DefaultDark : TextMateThemes.DefaultLight;
	}

	/// <summary>Tools &gt; Options &gt; Text Editor &gt; Custom Syntax Themes: import, rename and delete the user's syntax themes.</summary>
	[Contribution]
	public sealed class EditorCustomSyntaxThemesOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.PanelName}") { ParentCategory = KnownSettingCategories.TextEditor, Order = 5 };

		// Every change is saved when it is made, so there is nothing to save with the dialog.
		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => new CustomSyntaxThemesPanel(), panel => { }, cancellationToken);
	}

	/// <summary>Tools &gt; Options &gt; Text Editor &gt; Highlighting.</summary>
	[Contribution]
	public sealed class EditorHighlightingOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Dialog.Options.TextEditorOptions.EditHighlighting.Title}") { ParentCategory = KnownSettingCategories.TextEditor, Order = 6 };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => {
				var panel = new HighlightingOptions();
				panel.LoadOptions();
				return panel;
			}, panel => panel.SaveOptions(), cancellationToken);
	}

	/// <summary>Tools &gt; Options &gt; Coding &gt; Code Templates.</summary>
	[Contribution]
	public sealed class CodeTemplatesOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Dialog.Options.CodeTemplatesText}") { ParentCategory = KnownSettingCategories.Coding };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => {
				var panel = new SnippetOptionPanel();
				panel.LoadOptions();
				return panel;
			}, panel => panel.SaveOptions(), cancellationToken);
	}
}
