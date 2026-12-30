#pragma warning disable OD0001 // The obsolete contributions are still generated.
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The generator runs over this test assembly, whose [Contribution] commands are
// ExtensionCommandFactoryTests.RecordingCommand and ConstrainedCommand below (both in the Tools menu) and which has no
// [Contribution] Extension.
public class AddInManifestGeneratorTests
{
	[Contribution]
	public sealed class ConstrainedCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Constrained") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu, CommandPlacement.KnownPlacements.StandardToolBar],
			EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.cs$")
				& ActivationConstraint.SolutionState(SolutionState.Exists),
			VisibleWhen = !ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.designer\.cs$"),
			Shortcuts = [new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "K", ModifierKey.Control, "D8"), new CommandShortcut(ModifierKey.Alt, "F8")],
			Icon = "Icons.16x16.FindIcon",
			TooltipText = "Constrained tip",
			RunWhenNothingIsLoaded = true,
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	// A menu and a toolbar that list their children (VisualStudio.Extensibility's MenuConfiguration/ToolbarConfiguration),
	// in an owned context menu so the IDE menus the other tests check are unchanged.
	[Contribution]
	public static MenuConfiguration ListedMenu => new("Listed") {
		Placements = [CommandPlacement.ContextMenu("GeneratorTests.Host")],
		VisibleWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
		Children = [
			MenuChild.Command<ExtensionCommandFactoryTests.RecordingCommand>(),
			MenuChild.Group(MenuChild.Command<ConstrainedCommand>()),
			MenuChild.Menu(new MenuConfiguration("Nested") { Children = [MenuChild.Command<ConstrainedCommand>()] }),
			MenuChild.Separator,
			MenuChild.Command<ExtensionCommandFactoryTests.RecordingCommand>(),
		],
	};
	[Contribution]
	public sealed class DescribedCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Described") {
			Icon = "Icons.16x16.FindIcon", Description = "Finds things", IconSettings = IconSettings.IconAndText,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public sealed class TextOnlyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Text only") { IconSettings = IconSettings.None };

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public static ToolbarConfiguration DescribedToolbar => new("Described toolbar") {
		Children = [MenuChild.Command<DescribedCommand>(), MenuChild.Command<TextOnlyCommand>()],
	};

	[Fact]
	public void ToolbarCommands_ShowTheirDescriptionAndIconSettings()
	{
		XElement[] items = Generate().Descendants("ToolbarItem").Where(i => i.Attribute("class") != null).ToArray();
		XElement described = Assert.Single(items, i => ((string)i.Attribute("class")!).EndsWith("DescribedCommand"));
		Assert.Equal(("Finds things", "Described", "Icons.16x16.FindIcon"), ((string?)described.Attribute("tooltip"), (string?)described.Attribute("label"), (string?)described.Attribute("icon")));
		XElement textOnly = Assert.Single(items, i => ((string)i.Attribute("class")!).EndsWith("TextOnlyCommand"));
		Assert.Equal(("Text only", (string?)null), ((string?)textOnly.Attribute("label"), (string?)textOnly.Attribute("icon")));
	}

	[Contribution]
	public static ToolbarConfiguration ListedToolbar => new("Listed toolbar") {
		Children = [MenuChild.Command<ConstrainedCommand>(), MenuChild.Separator, MenuChild.Command<ConstrainedCommand>()],
	};

	[Fact]
	public void MenuAndToolbarConfigurations_ListTheirChildrenInOrder()
	{
		XElement addIn = Generate();
		XElement host = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == CommandPlacement.OwnedContextMenusPath + "/GeneratorTests.Host");
		string menuId = typeof(AddInManifestGeneratorTests).FullName + ".ListedMenu";
		XElement condition = Assert.Single(host.Elements("ComplexCondition"));
		Assert.Equal("Exclude", (string?)condition.Attribute("action"));
		XElement menu = Assert.Single(condition.Elements("MenuItem"));
		Assert.Equal((menuId, "Listed", "Menu"), ((string?)menu.Attribute("id"), (string?)menu.Attribute("label"), (string?)menu.Attribute("type")));
		// Each child, unwrapped from its conditions: a command by class, a separator, a submenu by label.
		static string Describe(XElement e) {
			while (e.Name == "ComplexCondition")
				e = e.Elements().Last();
			return (string?)e.Attribute("type") switch {
				"Separator" => "-",
				"Menu" => "menu:" + (string?)e.Attribute("label") + "[" + string.Join(",", e.Elements().Select(Describe)) + "]",
				_ => ((string)e.Attribute("class")!).Split('.', '+').Last(),
			};
		}
		Assert.Equal(new[] { "RecordingCommand", "-", "ConstrainedCommand", "-", "menu:Nested[ConstrainedCommand]", "-", "RecordingCommand" },
			menu.Elements().Select(Describe).ToArray());
		// The command's own placement already carries its shortcuts; the listed copies do not repeat them.
		Assert.Empty(menu.Descendants("MenuItem").Where(i => i.Attribute("shortcut") != null));

		XElement toolbar = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/ToolBar/" + typeof(AddInManifestGeneratorTests).FullName + ".ListedToolbar");
		Assert.Equal(new[] { "ConstrainedCommand", "-", "ConstrainedCommand" }, toolbar.Elements().Select(Describe).ToArray());
		Assert.All(toolbar.Descendants("ToolbarItem").Where(i => (string?)i.Attribute("type") != "Separator"), i => Assert.Equal("Icons.16x16.FindIcon", (string?)i.Attribute("icon")));
	}

	[Fact]
	public void MenuChildren_RejectInvalidDeclarations()
	{
		Assert.Throws<ArgumentException>(() => MenuChild.Group());
		Assert.Throws<ArgumentException>(() => new MenuConfiguration(" "));
		Assert.Throws<ArgumentNullException>(() => MenuChild.Menu(null!));
	}

	// Listed on the assembly's options page, ordered by declaring type and property name.
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.FeatureFlag PreviewFlag { get; } = new("generatorTests.preview", "%GeneratorTests.Preview%") { Description = "Try it", RequiresRestart = true };
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<bool> FlagSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.Boolean("generatorTests.flag", "A flag", true);
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<int> LimitSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.Integer("generatorTests.limit", "A limit", 7, minimum: 1, maximum: 99);
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<string> NameSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.String("generatorTests.name", "A name", "x");
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<string> StyleSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.Enum("generatorTests.style", "A style", "double",
		new("single", "Single quotes"), new("double", "%GeneratorTests.Double%"));
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<decimal> TimeoutSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.Decimal("generatorTests.timeout", "A timeout", 2.5m, minimum: 0.1m);
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<OpenDevelop.Extensibility.Settings.ArraySettingItem[]> RulesSetting { get; } = WithListOptions(OpenDevelop.Extensibility.Settings.Setting.ObjectArray("generatorTests.rules", "Some rules",
		new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty[] {
			new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.String("pattern", "%GeneratorTests.Pattern%", "*") { MaxStringLength = 40, Description = "Glob", Example = "*.md", Uniqueness = OpenDevelop.Extensibility.Settings.SettingUniquenessConstraint.CaseSensitive },
			new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Integer("weight", "Weight", 1) { Minimum = 0, IsEditable = false, EnvironmentVariableDefault = "OD_GENERATOR_TESTS_WEIGHT" },
		},
		new[] { new OpenDevelop.Extensibility.Settings.ArraySettingItem(new System.Collections.Generic.Dictionary<string, object> { ["pattern"] = "*.cs" }) }, uniqueItems: true));
	static T WithListOptions<T>(T setting) where T : OpenDevelop.Extensibility.Settings.Setting
	{
		setting.MinArrayLength = 1;
		setting.MaxArrayLength = 5;
		setting.AllowAdditionsAndRemovals = false;
		setting.AllowRemovals = true;
		setting.AllowItemEditing = false;
		setting.ItemsAreOrdered = true;
		setting.InitialFocusProperty = "weight";
		return setting;
	}
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<string> TokenSetting { get; } = WithRules(OpenDevelop.Extensibility.Settings.Setting.FormattedString("generatorTests.token", "A token", OpenDevelop.Extensibility.Settings.SettingStringFormat.Secret(), ""));
	static T WithRules<T>(T setting) where T : OpenDevelop.Extensibility.Settings.Setting
	{
		setting.VisibleWhen = OpenDevelop.Extensibility.Settings.SettingRule.Equal("generatorTests.flag", true);
		setting.EnabledWhen = OpenDevelop.Extensibility.Settings.SettingRule.NotEqual("generatorTests.name", "");
		setting.Messages = new[] {
			new OpenDevelop.Extensibility.Settings.SettingMessage("%GeneratorTests.TokenNote%"),
			new OpenDevelop.Extensibility.Settings.SettingMessage("Kept in plain text") {
				Severity = OpenDevelop.Extensibility.Settings.SettingMessageSeverity.Warning,
				VisibleWhen = OpenDevelop.Extensibility.Settings.SettingRule.Equal("generatorTests.flag", false),
			},
		};
		return setting;
	}
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<string[]> UnitsSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.EnumArray("generatorTests.units", "Some units",
		new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("px", "Pixels"), new("pt", "%GeneratorTests.Points%") }, new[] { "pt" }, toleratesInvalidValues: true);
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<string[]> UrlsSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.StringArray("generatorTests.urls", "Some URLs", new[] { "a", "b" }, maxStringLength: 200, uniqueItems: true);
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<string[]> WhenSetting { get; } = OpenDevelop.Extensibility.Settings.Setting.FormattedStringArray("generatorTests.when", "Some dates", OpenDevelop.Extensibility.Settings.SettingStringFormat.Date(), new[] { "2026-01-01" });
	// Categorized settings come after uncategorized ones, grouped by each category level's Order, not by name.
	static readonly OpenDevelop.Extensibility.Settings.SettingCategory GeneratorCategory = new("generatorTests", "Generator");
	static readonly OpenDevelop.Extensibility.Settings.SettingCategory LateCategory = new("late", "Late", GeneratorCategory) { Order = 2 };
	static readonly OpenDevelop.Extensibility.Settings.SettingCategory EarlyCategory = new("early", "%GeneratorTests.Early%", GeneratorCategory) { Order = 1 };
	static T InCategory<T>(T setting, OpenDevelop.Extensibility.Settings.SettingCategory category, string? description = null) where T : OpenDevelop.Extensibility.Settings.Setting
	{
		setting.ParentCategory = category;
		setting.Description = description;
		return setting;
	}
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<bool> ZaLateSetting { get; } = InCategory(OpenDevelop.Extensibility.Settings.Setting.Boolean("generatorTests.late", "Late flag", false), LateCategory);
	[Contribution]
	public static OpenDevelop.Extensibility.Settings.Setting<int> ZbEarlySetting { get; } = InCategory(OpenDevelop.Extensibility.Settings.Setting.Integer("generatorTests.early", "Early count", 1), EarlyCategory, "%GeneratorTests.EarlyHelp%");
	// File types: not settings, so not on the options page.
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.FileType Highlighted { get; } = new("generatorTests.highlighted", "Generator Test Files", ".gt1", ".gt2") {
		MimeType = "text/plain",
		Icon = "Icons.16x16.TextFileIcon",
		UsesLanguageServer = true,
	};
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.FileType Triggered { get; } = new("generatorTests.triggered", "Triggered Test Files", ".gt5") {
		UsesLanguageServer = true,
		CompletionTriggerCharacters = ",\"",
		UsesLanguageServerOutline = false, // draws its own outline
	};
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.FileType Roslyn { get; } = new("generatorTests.roslyn", "Roslyn Test Files", ".gt7", ".g+7") {
		UsesRoslyn = true,
	};
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.FileType Plain { get; } = new("generatorTests.plain", "Plain Test Files", ".gt3");
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.FileType Named { get; } = new("generatorTests.named", "Named Test Files", ".gt8") {
		FileNamePatterns = new[] { "Gt8file", "Gt8file.*" },
		TextMateLanguage = "dockerfile",
		UsesLanguageServer = true,
		InFileDialogs = false,
	};
	// Not a contribution: not listed.
	public static OpenDevelop.Extensibility.Settings.Setting<int> Hidden { get; } = OpenDevelop.Extensibility.Settings.Setting.Integer("generatorTests.hidden", "Hidden", 0);

	[Fact]
	public void FileTypes_BecomeFiltersIconsAndLanguageBindings()
	{
		XElement addIn = Generate();
		XElement[] filters = addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.FileFilterPath).Elements("FileFilter").ToArray();
		Assert.Equal(new[] {
			("generatorTests.highlighted", "AllFiles", "Generator Test Files (*.gt1;*.gt2)", "*.gt1;*.gt2", "text/plain"),
			("generatorTests.plain", "AllFiles", "Plain Test Files (*.gt3)", "*.gt3", (string?)null),
			("generatorTests.roslyn", "AllFiles", "Roslyn Test Files (*.gt7;*.g+7)", "*.gt7;*.g+7", (string?)null),
			("generatorTests.triggered", "AllFiles", "Triggered Test Files (*.gt5)", "*.gt5", (string?)null),
		}, filters.Select(f => ((string?)f.Attribute("id"), (string?)f.Attribute("insertbefore"), (string?)f.Attribute("name"),
			(string?)f.Attribute("extensions"), (string?)f.Attribute("mimeType"))).ToArray());

		XElement icon = Assert.Single(addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.FileIconsPath).Elements("Icon"));
		Assert.Equal((".gt1;.gt2", "Icons.16x16.TextFileIcon"), ((string?)icon.Attribute("extensions"), (string?)icon.Attribute("resource")));

		// A language-server file type gets the IDE's LSP completion and outline, resolved through an import of the IDE assembly.
		XElement[] bindings = addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.CodeCompletionPath).Elements("CodeCompletionBinding")
			.Where(b => (string?)b.Attribute("class") == typeof(ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCodeCompletionBinding).FullName).ToArray();
		Assert.Equal(new[] {
			(".gt1;.gt2", typeof(ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCodeCompletionBinding).FullName, (string?)null),
			(".gt8", typeof(ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCodeCompletionBinding).FullName, (string?)null),
			// A file type's own completion trigger characters ride on its codon.
			(".gt5", typeof(ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspCodeCompletionBinding).FullName, ",\""),
		}, bindings.Select(b => ((string?)b.Attribute("extensions"), (string?)b.Attribute("class"), (string?)b.Attribute("triggerCharacters"))).ToArray());
		XElement outline = addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.TextEditorExtensionsPath).Elements("TextEditorExtension")
			.First(e => (string?)e.Attribute("class") == typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceOutlineExtension).FullName);
		Assert.Equal((".gt1;.gt2", typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceOutlineExtension).FullName),
			((string?)outline.Attribute("extensions"), (string?)outline.Attribute("class")));
		// A file type that draws its own outline gets completion and code actions only.
		Assert.Equal(typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceContextActionsExtension).FullName,
			(string?)Assert.Single(addIn.Descendants("TextEditorExtension"), e => (string?)e.Attribute("extensions") == ".gt5").Attribute("class"));
		Assert.Contains(":ICSharpCode.SharpDevelop", addIn.Element("Runtime")!.Elements("Import").Select(i => (string?)i.Attribute("assembly")));

		// A Roslyn file type gets the IDE's Roslyn parser, completion and code actions, as the C# and VB bindings had them.
		XElement parser = Assert.Single(addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.ParsersPath).Elements("Parser"));
		Assert.Equal(typeof(ICSharpCode.SharpDevelop.Roslyn.RoslynParser).FullName, (string?)parser.Attribute("class"));
		var pattern = new System.Text.RegularExpressions.Regex((string)parser.Attribute("supportedfilenamepattern")!, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
		Assert.True(pattern.IsMatch("a.GT7") && pattern.IsMatch("a.g+7"));
		Assert.False(pattern.IsMatch("a.gt7x") || pattern.IsMatch("a.gg7"));
		Assert.Contains(addIn.Descendants("CodeCompletionBinding"), b => (string?)b.Attribute("extensions") == ".gt7;.g+7"
			&& (string?)b.Attribute("class") == typeof(ICSharpCode.SharpDevelop.Roslyn.RoslynCodeCompletionBinding).FullName);
		Assert.Contains(addIn.Descendants("TextEditorExtension"), e => (string?)e.Attribute("extensions") == ".gt7;.g+7"
			&& (string?)e.Attribute("class") == typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceContextActionsExtension).FullName);
		Assert.Contains("\"" + AddInManifestGenerator.ParsersPath + "\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "SharpDevelop", "Parser", "ParserService.cs")));

		// The paths are ones the IDE's own manifests read.
		string ide = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "ICSharpCode.SharpDevelop.addin"));
		Assert.Contains("\"" + AddInManifestGenerator.FileFilterPath + "\"", ide);
	}

	[Fact]
	public void FileNamePatterns_ReachTheGrammarCompletionAndOutline()
	{
		XElement addIn = Generate();
		Assert.Equal(AddInManifestGenerator.TextMateLanguagesPath, ICSharpCode.SharpDevelop.Editor.TextMateLanguageDescriptor.Path);
		XElement language = Assert.Single(addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.TextMateLanguagesPath).Elements());
		Assert.Equal(("TextMateLanguage", "dockerfile", ".gt8"), (language.Name.LocalName, (string?)language.Attribute("language"), (string?)language.Attribute("extensions")));
		XElement[] served = addIn.Descendants().Where(e => (string?)e.Attribute("extensions") == ".gt8").ToArray();
		Assert.Equal(new[] { "CodeCompletionBinding", "TextEditorExtension", "TextEditorExtension", "TextMateLanguage" }, served.Select(e => e.Name.LocalName).Order(StringComparer.Ordinal));
		// A language server's file type has the light bulb too.
		Assert.Contains(served, e => (string?)e.Attribute("class") == typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceContextActionsExtension).FullName);
		foreach (XElement codon in served) {
			string pattern = (string)codon.Attribute("fileNamePattern")!;
			foreach (string match in new[] { "/p/Gt8file", "/p/gt8file.dev", @"C:\p\Gt8file", "/p/a.gt8" })
				Assert.True(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(new[] { ".gt8" }, pattern, match), match);
			Assert.False(ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(new[] { ".gt8" }, pattern, "/p/OtherGt8file"));
		}
	}

	// A custom editor: a display binding, not a pad.
	[Contribution]
	public sealed class TestDocumentEditor : OpenDevelop.Extensibility.Documents.DocumentEditor
	{
		public override OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration DocumentEditorConfiguration => new("Test Editor", ".gt4", ".g+t");

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	// An editor offered for any file that opens none by itself.
	[Contribution]
	public sealed class TestAnyFileEditor : OpenDevelop.Extensibility.Documents.DocumentEditor
	{
		public override OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration DocumentEditorConfiguration
			=> new("Any File", OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration.AnyFile) { IsDefault = false };

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	// A secondary editor with its own file name pattern: a tab beside the file's editor, for some of its extension's files.
	[Contribution]
	public sealed class TestSecondaryEditor : OpenDevelop.Extensibility.Documents.DocumentEditor
	{
		public override OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration DocumentEditorConfiguration => new("Test View", ".gt6") {
			Secondary = true,
			FileNamePattern = @"\.only\.gt6$",
		};

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void BinaryDocumentEditors_CannotBeSecondary_AndTheirModelCarriesBase64()
	{
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("B", ".bin") { Binary = true, Secondary = true });
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("B", ".bin") { Secondary = true, Binary = true });
		var model = new OpenDevelop.Extensibility.Documents.BinaryDocumentModel();
		Assert.Empty(model.GetBytes());
		model.SetBytes([0, 1, 255]);
		Assert.Equal("AAH/", model.Text);
		Assert.Equal(new byte[] { 0, 1, 255 }, model.GetBytes());
	}

	// Two commands in an Analysis submenu: the later type name comes first by Order, the other after a separator.
	[Contribution]
	public sealed class ASubmenuCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Second") {
			Placements = [CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "GeneratorTests", "Generator Tests")],
			Order = 2,
			SeparatorBefore = true,
			InsertBefore = "AnalysisEnd",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public sealed class BSubmenuCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("First") {
			Placements = [CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "GeneratorTests", "Generator Tests")],
			Order = 1,
			EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
			InsertAfter = "AnalysisStart",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	// A command's MenuItem or ToolbarItem inside the conditions that wrap it.
	static XElement CommandItemIn(XElement element)
		=> element.DescendantsAndSelf().First(e => e.Name.LocalName is "MenuItem" or "ToolbarItem");

	[Fact]
	public void SubmenuCommands_ShareOneMenuItem_InOrder_WithSeparators()
	{
		XElement analysis = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/MainMenu/Analysis");
		XElement menu = Assert.Single(analysis.Elements("MenuItem"));
		Assert.Equal("GeneratorTests", (string?)menu.Attribute("id"));
		Assert.Equal("Menu", (string?)menu.Attribute("type"));
		Assert.Equal("Generator Tests", (string?)menu.Attribute("label"));
		var children = menu.Elements().ToList();
		Assert.Equal(3, children.Count);
		Assert.Equal("ComplexCondition", children[0].Name.LocalName); // B, disabled without a solution
		Assert.Equal(typeof(BSubmenuCommand).FullName, (string?)CommandItemIn(children[0]).Attribute("class"));
		Assert.Equal("Separator", (string?)children[1].Attribute("type"));
		Assert.Equal(typeof(ASubmenuCommand).FullName, (string?)CommandItemIn(children[2]).Attribute("class"));
		// InsertBefore anchors the item and its separator to an IDE item.
		Assert.Equal("AnalysisEnd", (string?)children[1].Attribute("insertbefore"));
		Assert.Equal("AnalysisEnd", (string?)CommandItemIn(children[2]).Attribute("insertbefore"));
		Assert.Null(CommandItemIn(children[0]).Attribute("insertbefore"));
		Assert.Equal("AnalysisStart", (string?)CommandItemIn(children[0]).Attribute("insertafter"));
		Assert.Equal("/SharpDevelop/Workbench/MainMenu/Analysis/GeneratorTests",
			CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "GeneratorTests", "x").AddInTreePath);
		Assert.Throws<ArgumentException>(() => CommandPlacement.Submenu(CommandPlacement.KnownPlacements.StandardToolBar, "X", "x"));
		Assert.Throws<ArgumentException>(() => CommandPlacement.Submenu(CommandPlacement.KnownPlacements.ToolsMenu, "a/b", "x"));
		Assert.Equal("/SharpDevelop/Workbench/ToolBar/Search", CommandPlacement.ToolBar("Search").AddInTreePath);
		Assert.True(CommandPlacement.ToolBar("Search").IsToolBar);
		Assert.Throws<ArgumentException>(() => CommandPlacement.ToolBar("a/b"));
	}

	// A command positioned per placement (CommandPlacement.WithInsertPosition): on a pad toolbar between two of the pad's
	// buttons, in an owned context menu by its own InsertBefore, and on a second toolbar with no position at all.
	static CommandPlacement PositionedToolBar { get; } = CommandPlacement.PadToolBar("GeneratorTestsPad");
	static CommandPlacement PositionedMenu { get; } = CommandPlacement.ContextMenu("GeneratorTests.Positioned");
	static CommandPlacement UnpositionedToolBar { get; } = CommandPlacement.PadToolBar("GeneratorTestsPad2");

	[Contribution]
	public sealed class PositionedCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Positioned") {
			Placements = [PositionedToolBar.WithInsertPosition(insertBefore: "PadStop", insertAfter: "PadRun"), PositionedMenu, UnpositionedToolBar],
			Icon = "Icons.16x16.RunProgramIcon",
			SeparatorBefore = true,
			InsertBefore = "MenuAnchor",
			InsertAfter = "MenuStart",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	// A menu whose placement carries its own position, which replaces the menu's InsertBefore there.
	[Contribution]
	public static MenuConfiguration PositionedMenuConfiguration => new("Positioned Menu") {
		Placements = [CommandPlacement.ContextMenu("GeneratorTests.PositionedMenuHost").WithInsertPosition(insertAfter: "HostFirst")],
		Children = [MenuChild.Command<PositionedCommand>()],
		InsertBefore = "Ignored",
	};

	static XElement PathOf(string name) => Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == name);

	[Fact]
	public void PlacementInsertPosition_PositionsAToolbarItem_AndReplacesTheCommandsOwnInThatPlacementOnly()
	{
		var toolBar = PathOf(PositionedToolBar.AddInTreePath).Elements().ToList();
		Assert.Equal(2, toolBar.Count);
		Assert.Equal(("Separator", "PadStop", null), ((string?)toolBar[0].Attribute("type"), (string?)toolBar[0].Attribute("insertbefore"), (string?)toolBar[0].Attribute("insertafter")));
		XElement button = CommandItemIn(toolBar[1]);
		Assert.Equal("ToolbarItem", button.Name.LocalName);
		Assert.Equal(("PadStop", "PadRun"), ((string?)button.Attribute("insertbefore"), (string?)button.Attribute("insertafter")));

		// In a menu without a position of its own the command's InsertBefore/InsertAfter still apply.
		var menu = PathOf(PositionedMenu.AddInTreePath).Elements().ToList();
		Assert.Equal("MenuAnchor", (string?)menu[0].Attribute("insertbefore"));
		XElement item = CommandItemIn(menu[1]);
		Assert.Equal(("MenuAnchor", "MenuStart"), ((string?)item.Attribute("insertbefore"), (string?)item.Attribute("insertafter")));

		// On a toolbar without one the command's anchors, which name menu items, do not apply.
		var unpositioned = PathOf(UnpositionedToolBar.AddInTreePath).Elements().ToList();
		Assert.All(unpositioned.SelectMany(e => e.DescendantsAndSelf()), e =>
			Assert.Equal((null, null), ((string?)e.Attribute("insertbefore"), (string?)e.Attribute("insertafter"))));
	}

	[Fact]
	public void PlacementInsertPosition_ReplacesAMenusOwn_AndKeepsTheRestOfThePlacement()
	{
		XElement menu = CommandItemIn(PathOf("/OpenDevelop/Extensibility/ContextMenus/GeneratorTests.PositionedMenuHost").Elements().Single());
		Assert.Equal((null, "HostFirst"), ((string?)menu.Attribute("insertbefore"), (string?)menu.Attribute("insertafter")));
		// The children of the extension's own menu keep their declared order.
		Assert.Null(CommandItemIn(menu.Elements().Last()).Attribute("insertbefore"));

		var submenu = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "S", "Sub", insertBefore: "End", order: 3, separatorBefore: true);
		var positioned = submenu.WithInsertPosition(insertBefore: "X");
		Assert.Equal((submenu.AddInTreePath, submenu.IsToolBar, submenu.Parent, submenu.SubmenuId, submenu.SubmenuDisplayName, submenu.SubmenuInsertBefore, submenu.SubmenuOrder, submenu.SubmenuSeparatorBefore),
			(positioned.AddInTreePath, positioned.IsToolBar, positioned.Parent, positioned.SubmenuId, positioned.SubmenuDisplayName, positioned.SubmenuInsertBefore, positioned.SubmenuOrder, positioned.SubmenuSeparatorBefore));
		Assert.Equal(("X", null, true), (positioned.InsertBefore, positioned.InsertAfter, positioned.HasInsertPosition));
		Assert.False(submenu.HasInsertPosition);
		Assert.True(PositionedToolBar.WithInsertPosition(insertAfter: "A").IsToolBar);
		Assert.Throws<ArgumentException>(() => submenu.WithInsertPosition());
	}

	// A top-level menu shown only for one view, with a nested submenu that comes after a command, and an owned context menu.
	static CommandPlacement FormatMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.MainMenu, "GeneratorFormat", "Format",
		insertAfter: "Debug", insertBefore: "Tools",
		visibleWhen: ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, "^Generator\\.View$"));

	[Contribution]
	public sealed class FormatNestedCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Nested") {
			Placements = [CommandPlacement.Submenu(FormatMenu, "Align", "Align", order: 20, separatorBefore: true)],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public sealed class FormatTopCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Top") {
			Placements = [FormatMenu, CommandPlacement.ContextMenu("GeneratorTests.Menu")],
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Fact]
	public void Submenus_CanBeTopLevel_Conditional_AndOrdered_AndContextMenusAreOwned()
	{
		XElement addIn = Generate();
		XElement main = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/MainMenu");
		XElement condition = Assert.Single(main.Elements());
		Assert.Equal(("ComplexCondition", "Exclude"), (condition.Name.LocalName, (string?)condition.Attribute("action")));
		Assert.Equal("Shell.ActiveViewType", (string?)condition.Element("And")!.Element("Condition")!.Attribute("key"));
		XElement format = Assert.Single(condition.Elements("MenuItem"));
		Assert.Equal(("GeneratorFormat", "Menu", "Debug", "Tools"), ((string?)format.Attribute("id"), (string?)format.Attribute("type"),
			(string?)format.Attribute("insertafter"), (string?)format.Attribute("insertbefore")));
		// The nested submenu (order 20) follows the command (order 10) though it was created first, its separator before it.
		var children = format.Elements().ToList();
		Assert.Equal(3, children.Count);
		Assert.Equal(typeof(FormatTopCommand).FullName, (string?)CommandItemIn(children[0]).Attribute("class"));
		Assert.Equal("Separator", (string?)children[1].Attribute("type"));
		Assert.Equal(("Align", "Menu"), ((string?)children[2].Attribute("id"), (string?)children[2].Attribute("type")));
		Assert.Equal(typeof(FormatNestedCommand).FullName, (string?)CommandItemIn(Assert.Single(children[2].Elements())).Attribute("class"));

		Assert.Equal(CommandPlacement.OwnedContextMenusPath + "/GeneratorTests.Menu", CommandPlacement.ContextMenu("GeneratorTests.Menu").AddInTreePath);
		XElement owned = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == CommandPlacement.OwnedContextMenusPath + "/GeneratorTests.Menu");
		Assert.Equal(typeof(FormatTopCommand).FullName, (string?)CommandItemIn(Assert.Single(owned.Elements())).Attribute("class"));
		Assert.Throws<ArgumentException>(() => CommandPlacement.ContextMenu("a/b"));
	}

	sealed class HostClass { }

	[Fact]
	public void HostMenuItems_GoInMenus_AndTheIdeCommandsKeepTheIdeLabels()
	{
		var menu = CommandPlacement.ContextMenu("GeneratorTests.Host");
		var paste = HostContribution.HostCommandItem(HostCommand.Paste, menu, order: 3);
		Assert.Equal((HostContributionKind.HostCommand, HostCommand.Paste, 3), (paste.Kind, paste.Command, paste.Order));
		Assert.Throws<ArgumentOutOfRangeException>(() => HostContribution.HostCommandItem((HostCommand)99, menu));
		// The IDE routes these names to its own commands (a MenuItem's "command" attribute); each one's label and icon
		// are the Edit menu's.
		string ide = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "ICSharpCode.SharpDevelop.addin"));
		foreach (HostCommand known in Enum.GetValues<HostCommand>().Where(c => c != HostCommand.ToggleBreakpoint))
			Assert.Contains("command = \"" + known + "\"", ide.Replace("command=\"", "command = \""));
		// Toggle Breakpoint is the Debug menu's item, included where it is placed.
		XElement shell = AddInManifestGenerator.Generate(typeof(ICSharpCode.SharpDevelop.Extensibility.ShellExtension).Assembly, isHostAssembly: true).Root!;
		Assert.Single(shell.Descendants("MenuItem"), i => (string?)i.Attribute("id") == "Toggle Breakpoint");
		var toolBar = CommandPlacement.PadToolBar("GeneratorTests");
		// A drop-down button is a menu placed on a toolbar.
		var dropDown = CommandPlacement.ToolBarDropDown(toolBar, "Options", "Options", "Icons.16x16.Options", order: 7);
		Assert.Equal((toolBar.AddInTreePath + "/Options", false, "Icons.16x16.Options", 7), (dropDown.AddInTreePath, dropDown.IsToolBar, dropDown.DropDownIcon?.Name, dropDown.SubmenuOrder));
		Assert.Throws<ArgumentException>(() => CommandPlacement.ToolBarDropDown(menu, "Options", "Options", "I"));
		Assert.Throws<ArgumentException>(() => CommandPlacement.ToolBarDropDown(toolBar, "Options", "Options", " "));
	}

	public interface IGeneratorContract { }
	sealed class GeneratorContractImplementation : IGeneratorContract { }
	interface IHiddenContract { }

	// VS's name for the same contribution: a BrokeredServiceConfiguration is written as the service contract.
	[Fact]
	public void BrokeredServiceConfiguration_IsAServiceContract()
	{
		var configuration = new BrokeredServiceConfiguration(typeof(IGeneratorContract), typeof(GeneratorContractImplementation));
		Assert.Equal((typeof(IGeneratorContract), typeof(GeneratorContractImplementation)), (configuration.Contract, configuration.ImplementationType));
		Assert.Equal((HostContributionKind.ServiceContract, typeof(IGeneratorContract), typeof(GeneratorContractImplementation)),
			(configuration.HostContribution!.Kind, configuration.HostContribution.Contract, configuration.HostContribution.Type));
		Assert.Null(configuration.Name);
		Assert.Throws<ArgumentException>(() => new BrokeredServiceConfiguration(typeof(IHiddenContract), typeof(HostClass)));
		Assert.Throws<ArgumentException>(() => new BrokeredServiceConfiguration(typeof(IGeneratorContract), typeof(HostClass)));
		Assert.Throws<ArgumentNullException>(() => new BrokeredServiceConfiguration(typeof(IGeneratorContract), null!));
	}

	[Fact]
	public void ServiceContracts_AndContractImplementations_NameAPublicInterface()
	{
		var service = HostContribution.ServiceContract(typeof(IGeneratorContract), typeof(GeneratorContractImplementation));
		Assert.Equal((HostContributionKind.ServiceContract, typeof(IGeneratorContract), typeof(GeneratorContractImplementation)), (service.Kind, service.Contract, service.Type));
		// The path the IDE's ServiceDoozer reads (CoreStartup).
		Assert.Equal(AddInManifestGenerator.ServicesPath, AddInManifestGenerator.HostContributionPath(service));
		Assert.Contains("\"" + AddInManifestGenerator.ServicesPath + "\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Core", "Project", "Src", "AddInTree", "CoreStartup.cs")));
		Assert.Throws<ArgumentException>(() => HostContribution.ServiceContract(typeof(GeneratorContractImplementation), typeof(GeneratorContractImplementation)));
		Assert.Throws<ArgumentException>(() => HostContribution.ServiceContract(typeof(IHiddenContract), typeof(HostClass)));
		Assert.Throws<ArgumentException>(() => HostContribution.ServiceContract(typeof(IGeneratorContract), typeof(HostClass)));

		var implementation = HostContribution.ContractImplementation(typeof(IGeneratorContract), typeof(GeneratorContractImplementation));
		Assert.Equal(HostContributionKind.ContractImplementation, implementation.Kind);
		Assert.Equal("/OpenDevelop/Extensibility/Contracts/" + typeof(IGeneratorContract).FullName, AddInManifestGenerator.HostContributionPath(implementation));
		Assert.Equal(HostContribution.ContractImplementationsPath(typeof(IGeneratorContract)), AddInManifestGenerator.HostContributionPath(implementation));
		Assert.Throws<ArgumentException>(() => HostContribution.ContractImplementation(typeof(IGeneratorContract), typeof(HostClass)));

		// The path the IDE's tree node factory service reads.
		Assert.Equal(AddInManifestGenerator.TreeNodeFactoriesPath, AddInManifestGenerator.HostContributionPath(HostContribution.TreeNodeFactory(typeof(HostClass))));
		Assert.Contains("\"" + AddInManifestGenerator.TreeNodeFactoriesPath + "\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "Dom", "TreeNodeFactoryService.cs")));
		Assert.Same(typeof(HostClass), HostContribution.Pad(typeof(HostClass), "P", OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Left, toolPane: typeof(HostClass)).ToolPane);
		Assert.Throws<ArgumentException>(() => HostContribution.Pad(typeof(HostClass), "P", OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Left, toolPane: typeof(Command)));

		// The path the IDE's ToolTipRequestService reads; the insert id is kept.
		var toolTips = HostContribution.TextEditorToolTipProvider(typeof(HostClass), insertAfter: "DefaultDebuggerToolTips");
		Assert.Equal((AddInManifestGenerator.TextEditorToolTipsPath, "DefaultDebuggerToolTips"), (AddInManifestGenerator.HostContributionPath(toolTips), toolTips.InsertAfter));
		Assert.Contains("\"" + AddInManifestGenerator.TextEditorToolTipsPath + "\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "Editor", "ToolTipService.cs")));
		// A completion binding for every file has no extensions; one for some files must name them.
		Assert.Empty(HostContribution.CodeCompletionBindingForAllFiles(typeof(HostClass)).Extensions);
		Assert.Throws<ArgumentException>(() => HostContribution.CodeCompletionBinding(typeof(HostClass)));

		// A routed command item names a static property of a class in any assembly, such as AvalonEdit's commands.
		var routed = HostContribution.RoutedCommandItem(typeof(System.Windows.Input.ApplicationCommands), nameof(System.Windows.Input.ApplicationCommands.Copy),
			"Copy", CommandPlacement.KnownPlacements.EditMenu, insertBefore: "Paste");
		Assert.Equal((HostContributionKind.RoutedCommand, "Copy", "Paste"), (routed.Kind, routed.CommandName, routed.InsertBefore));
		Assert.Throws<ArgumentException>(() => HostContribution.RoutedCommandItem(typeof(HostClass), "", "Copy", CommandPlacement.KnownPlacements.EditMenu));
		// A display binding keeps the id others insert before (the text editor's "Text").
		var text = HostContribution.DisplayBinding(typeof(HostClass), ".*", secondary: false, id: "Text", insertBefore: "ShellExecute");
		Assert.Equal(("Text", "ShellExecute"), (text.Id, text.InsertBefore));
		// The path the IDE's launch target drop-down reads its device sources from.
		Assert.Equal(AddInManifestGenerator.LaunchTargetDeviceSourcesPath, AddInManifestGenerator.HostContributionPath(HostContribution.LaunchTargetDeviceSource(typeof(HostClass))));
		Assert.Contains("\"" + AddInManifestGenerator.LaunchTargetDeviceSourcesPath + "\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "Src", "Project", "Behaviors", "LaunchTargetDevices.cs")));
		Assert.Equal(HostCommand.ToggleBreakpoint, HostContribution.HostCommandItem(HostCommand.ToggleBreakpoint, CommandPlacement.KnownPlacements.TextEditorContextMenu).Command);
	}

	[Fact]
	public void HostContributions_NeedAConcreteClass_AndAPanelTitle_AndRequireAnInProcessExtension()
	{
		var behavior = HostContribution.ProjectBehavior(typeof(HostClass), ActivationConstraint.SolutionState(SolutionState.Exists));
		Assert.Equal(HostContributionKind.ProjectBehavior, behavior.Kind);
		Assert.NotNull(behavior.When);
		Assert.Throws<ArgumentException>(() => HostContribution.ProjectBehavior(typeof(Command)));
		Assert.Throws<ArgumentException>(() => HostContribution.ProjectOptionsPanel(typeof(HostClass), " "));
		Assert.Equal("Launch", HostContribution.ProjectOptionsPanel(typeof(HostClass), "Launch").DisplayName);
		var language = HostContribution.LanguageBinding(typeof(HostClass), ".xaml", ".xml");
		Assert.Equal(HostContributionKind.LanguageBinding, language.Kind);
		Assert.Equal(new[] { ".xaml", ".xml" }, language.Extensions);
		Assert.Throws<ArgumentException>(() => HostContribution.LanguageBinding(typeof(HostClass)));
		Assert.Throws<ArgumentException>(() => HostContribution.LanguageBinding(typeof(HostClass), "xaml"));

		var pad = HostContribution.Pad(typeof(HostClass), "Pad", OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Bottom, "Icons.16x16.Console", "Tools", hidden: true);
		Assert.Equal(("Pad", "Tools", "Icons.16x16.Console", true), (pad.DisplayName, pad.Category, pad.Icon?.Name, pad.Hidden));
		Assert.Throws<ArgumentException>(() => HostContribution.Pad(typeof(HostClass), "", OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Bottom));
		Assert.Throws<ArgumentException>(() => HostContribution.Pad(typeof(HostClass), "Pad", OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DocumentWell));
		// The generated "Bottom, Hidden" is the flags form PadDescriptor parses.
		Assert.Equal(ICSharpCode.SharpDevelop.DefaultPadPositions.Bottom | ICSharpCode.SharpDevelop.DefaultPadPositions.Hidden,
			Enum.Parse<ICSharpCode.SharpDevelop.DefaultPadPositions>("Bottom, Hidden"));

		Assert.Equal(OptionsCategory.Tools, HostContribution.OptionsPanel(typeof(HostClass), "Panel", OptionsCategory.Tools).OptionsCategory);
		Assert.Throws<ArgumentException>(() => HostContribution.OptionsPanel(typeof(HostClass), " ", OptionsCategory.General));
		// The nodes the IDE's own manifests define.
		Assert.Equal("/SharpDevelop/Dialogs/OptionsDialog/UIOptions", AddInManifestGenerator.OptionsPath(OptionsCategory.General));
		Assert.Equal("/SharpDevelop/Dialogs/OptionsDialog/TextEditorOptions", AddInManifestGenerator.OptionsPath(OptionsCategory.TextEditor));

		var control = HostContribution.ToolBarControl(typeof(HostClass), CommandPlacement.PadToolBar("TerminalPad"), insertBefore: "X");
		Assert.Equal("/SharpDevelop/Pads/TerminalPad/ToolBar", control.ToolBar!.AddInTreePath);
		Assert.Equal("X", control.InsertBefore);
		Assert.Throws<ArgumentException>(() => HostContribution.ToolBarControl(typeof(HostClass), CommandPlacement.KnownPlacements.ToolsMenu));
		Assert.Throws<ArgumentException>(() => CommandPlacement.PadToolBar("a/b"));

		var display = HostContribution.DisplayBinding(typeof(HostClass), @"\.ui$", secondary: true);
		Assert.Equal((HostContributionKind.DisplayBinding, @"\.ui$", true), (display.Kind, display.FileNamePattern, display.Secondary));
		Assert.Throws<ArgumentException>(() => HostContribution.DisplayBinding(typeof(HostClass), "", false));
		Assert.ThrowsAny<ArgumentException>(() => HostContribution.DisplayBinding(typeof(HostClass), "(", false));
		Assert.Equal(new[] { ".ui" }, HostContribution.CodeCompletionBinding(typeof(HostClass), ".ui").Extensions);
		Assert.Throws<ArgumentException>(() => HostContribution.CodeCompletionBinding(typeof(HostClass), "ui"));
		// Each kind has its own path, so one extension's contributions of different kinds are not mixed.
		Assert.Equal(AddInManifestGenerator.DisplayBindingsPath, AddInManifestGenerator.HostContributionPath(display));
		Assert.Equal(AddInManifestGenerator.CodeCompletionPath, AddInManifestGenerator.HostContributionPath(HostContribution.CodeCompletionBinding(typeof(HostClass), ".ui")));
		Assert.Equal(AddInManifestGenerator.ProjectBehaviorsPath, AddInManifestGenerator.HostContributionPath(behavior));
		Assert.Equal(AddInManifestGenerator.ProjectOptionsPath, AddInManifestGenerator.HostContributionPath(HostContribution.ProjectOptionsPanel(typeof(HostClass), "Launch")));
		Assert.Equal(AddInManifestGenerator.PadsPath, AddInManifestGenerator.HostContributionPath(pad));
		Assert.Equal("/SharpDevelop/HotReload/Adapters", AddInManifestGenerator.HostContributionPath(HostContribution.HotReloadAdapter(typeof(HostClass))));

		var url = HostContribution.UrlDisplayBinding(typeof(HostClass), "^ilspy://", "Decompiler");
		Assert.Equal((true, "Decompiler"), (url.UrlBased, url.DisplayName));
		Assert.Equal(AddInManifestGenerator.UrlDisplayBindingsPath, AddInManifestGenerator.HostContributionPath(url));
		Assert.Equal(AddInManifestGenerator.ParsersPath, AddInManifestGenerator.HostContributionPath(HostContribution.Parser(typeof(HostClass), "^ilspy://")));
		Assert.ThrowsAny<ArgumentException>(() => HostContribution.Parser(typeof(HostClass), "("));
		Assert.True(HostContribution.ToolBarControl(typeof(HostClass), CommandPlacement.ToolBar("X"), separatorBefore: true).SeparatorBefore);
		// Each service's path is the one the IDE reads its providers from.
		string Source(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepositoryRoot(), "src", "Main" }.Concat(parts).ToArray()));
		foreach (var (service, source) in new[] {
			(HostService.NavigateToEntity, Source("Base", "Project", "Src", "Services", "NavigationService", "NavigationService.cs")),
			(HostService.DecompiledSourceNavigator, Source("Base", "Project", "Debugging", "IDecompiledSourceNavigator.cs")),
			(HostService.DecompiledSymbolProvider, Source("Base", "Project", "Debugging", "IDecompiledSymbolProvider.cs")),
			(HostService.LayoutTemplate, Source("SharpDevelop", "Workbench", "LayoutConfiguration.cs")),
			(HostService.ReadOnlyNodes, Source("Base", "Project", "Project", "ReadOnlyNodes.cs")),
		}) {
			var provider = HostContribution.Service(typeof(HostClass), service);
			Assert.Equal(AddInManifestGenerator.ServicePath(service), AddInManifestGenerator.HostContributionPath(provider));
			Assert.Contains("\"" + AddInManifestGenerator.ServicePath(service) + "\"", source);
		}
		Assert.Contains("\"" + AddInManifestGenerator.UrlDisplayBindingsPath + "\"", Source("SharpDevelop", "Workbench", "DisplayBinding", "DisplayBindingService.cs"));

		var editorExtension = HostContribution.TextEditorExtension(typeof(HostClass), ".cs", ".vb");
		Assert.Equal(AddInManifestGenerator.TextEditorExtensionsPath, AddInManifestGenerator.HostContributionPath(editorExtension));
		Assert.Equal(new[] { ".cs", ".vb" }, editorExtension.Extensions);
		var templateCommand = HostContribution.ProjectTemplateCommand(typeof(HostClass), "/AddIns/X/TemplateCommands/Install");
		Assert.Equal("/AddIns/X/TemplateCommands", AddInManifestGenerator.HostContributionPath(templateCommand));
		Assert.Throws<ArgumentException>(() => HostContribution.ProjectTemplateCommand(typeof(HostClass), "Install"));
		Assert.Throws<ArgumentException>(() => HostContribution.ProjectTemplateCommand(typeof(HostClass), "/AddIns/"));
		var templates = HostContribution.EmbeddedTemplates(typeof(HostClass), "X.Templates");
		Assert.Equal(("X.Templates", AddInManifestGenerator.BackendTemplatesPath), (templates.TemplatesResourceNamespace, AddInManifestGenerator.HostContributionPath(templates)));
		Assert.Throws<ArgumentException>(() => HostContribution.EmbeddedTemplates(typeof(HostClass), " "));
		var grouped = HostContribution.OptionsPanel(typeof(HostClass), "General", "${res:X.Options}");
		Assert.Equal(("${res:X.Options}", AddInManifestGenerator.OptionsDialogPath), (grouped.OptionsGroup, AddInManifestGenerator.HostContributionPath(grouped)));
		Assert.Throws<ArgumentException>(() => HostContribution.OptionsPanel(typeof(HostClass), "General", " "));
	}

	[Fact]
	public void ProjectLanguages_CheckTheirDeclaration()
	{
		var guid = new Guid("F2A71F9B-5D33-465A-A702-920D77279786");
		var language = new OpenDevelop.Extensibility.Projects.ProjectLanguage("F#", "F# Project Files", guid, ".fsproj", typeof(HostClass), ".fs");
		Assert.Equal(new[] { ".fs" }, language.SourceExtensions);
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.ProjectLanguage("F;#", "x", guid, ".fsproj", typeof(HostClass), ".fs"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.ProjectLanguage("F#", "x", Guid.Empty, ".fsproj", typeof(HostClass), ".fs"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.ProjectLanguage("F#", "x", guid, "fsproj", typeof(HostClass), ".fs"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.ProjectLanguage("F#", "x", guid, ".fsproj", typeof(HostClass)));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.ProjectLanguage("F#", "x", guid, ".fsproj", typeof(Command), ".fs"));
		var subcategory = new OpenDevelop.Extensibility.Projects.TemplateSubcategory("${res:Templates.File.Categories.WindowsApplications}", 10);
		Assert.Equal(("${res:Templates.File.Categories.WindowsApplications}", 10), (subcategory.Name, subcategory.SortOrder));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.TemplateSubcategory(" ", 1));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.ProjectOptionsTab(typeof(HostClass), " "));
		// The IDE's ProjectActive condition and this key both read IProject.Language.
		Assert.Equal("Project.Language", ClientContextKey.Project.Language);
	}

	[Fact]
	public void ProjectKeys_ReadTheSdksAndPackageReferencesOfAProjectFile()
	{
		var facts = ICSharpCode.SharpDevelop.Extensibility.ProjectFileFacts.Parse(XDocument.Parse("""
			<Project Sdk="Microsoft.NET.Sdk.Web">
			  <Sdk Name="Aspire.AppHost.Sdk" Version="9.0.0" />
			  <ItemGroup>
			    <PackageReference Include="Microsoft.AspNetCore.OpenApi" />
			    <PackageReference Update="Serilog" />
			  </ItemGroup>
			</Project>
			"""));
		Assert.Equal("Microsoft.NET.Sdk.Web;Aspire.AppHost.Sdk", facts.Sdks);
		Assert.Equal("Microsoft.AspNetCore.OpenApi;Serilog", facts.PackageReferences);
		Assert.True(ICSharpCode.SharpDevelop.Extensibility.ExtensionClientContextConditionEvaluator.Matches(
			ClientContextKey.Project.Sdks, @"(^|;)Microsoft\.NET\.Sdk\.Web", _ => facts.Sdks));
		Assert.Equal("", ICSharpCode.SharpDevelop.Extensibility.ProjectFileFacts.Read(null).Sdks);
	}

	[Fact]
	public void DocumentEditorsThatReadTheirFile_CannotBeSecondaryOrBinary()
	{
		Assert.True(new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("R", ".big") { ReadsFile = true }.ReadsFile);
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("R", ".big") { ReadsFile = true, Secondary = true });
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("R", ".big") { Binary = true, ReadsFile = true });
	}

	[Fact]
	public void SecondaryDocumentEditors_BecomeSecondaryDisplayBindings()
	{
		XElement binding = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.DisplayBindingsPath).Elements("DisplayBinding"),
			b => (string?)b.Attribute("class") == typeof(TestSecondaryEditor).FullName);
		Assert.Equal(("Test View", "Secondary", @"\.only\.gt6$", (string?)null),
			((string?)binding.Attribute("title"), (string?)binding.Attribute("type"), (string?)binding.Attribute("fileNamePattern"), (string?)binding.Attribute("insertbefore")));
		Assert.ThrowsAny<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("Bad", ".x") { FileNamePattern = "(" });
		// The IDE's binding for an extension editor serves both kinds.
		Assert.True(typeof(ICSharpCode.SharpDevelop.Workbench.ISecondaryDisplayBinding).IsAssignableFrom(typeof(ExtensionDisplayBinding)));
	}

	[Fact]
	public void DocumentEditorsThatAreNotTheDefault_ComeAfterTheTextEditor()
	{
		XElement binding = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.DisplayBindingsPath).Elements("DisplayBinding"),
			b => (string?)b.Attribute("class") == typeof(TestAnyFileEditor).FullName);
		Assert.Equal((".", (string?)null, (string?)null),
			((string?)binding.Attribute("fileNamePattern"), (string?)binding.Attribute("insertbefore"), (string?)binding.Attribute("type")));
		// The IDE asks the binding too: it takes the file when the user picks it, and is never preferred.
		var ide = new ExtensionDisplayBinding(typeof(TestAnyFileEditor), (_, _) => throw new NotSupportedException());
		Assert.False(ide.IsPreferredBindingForFile(ICSharpCode.Core.FileName.Create("/a/b.bin")));
		Assert.True(ide.CanCreateContentForFile(ICSharpCode.Core.FileName.Create("/a/b.bin")));
		Assert.True(new ExtensionDisplayBinding(typeof(TestDocumentEditor), (_, _) => throw new NotSupportedException())
			.IsPreferredBindingForFile(ICSharpCode.Core.FileName.Create("/a/b.gt4")));

		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("S", ".s") { UsesStreams = true, Binary = true });
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("S", ".s") { ReadsFile = true, UsesStreams = true });
		Assert.True(new OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration("S", ".s") { UsesStreams = true, Secondary = true }.Secondary);
	}

	[Fact]
	public void DocumentEditors_BecomeDisplayBindings()
	{
		XElement addIn = Generate();
		XElement binding = Assert.Single(addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.DisplayBindingsPath).Elements("DisplayBinding"),
			b => (string?)b.Attribute("class") == typeof(TestDocumentEditor).FullName);
		string type = typeof(TestDocumentEditor).FullName!;
		Assert.Equal((type, "Test Editor", type, @"\.(gt4|g\+t)$"),
			((string?)binding.Attribute("id"), (string?)binding.Attribute("title"), (string?)binding.Attribute("class"), (string?)binding.Attribute("fileNamePattern")));
		Assert.Equal("Text", (string?)binding.Attribute("insertbefore"));
		Assert.Matches((string)binding.Attribute("fileNamePattern")!, "a.g+t");
		Assert.DoesNotMatch((string)binding.Attribute("fileNamePattern")!, "a.ggt");
		// Not also a pad.
		Assert.DoesNotContain(addIn.Descendants(), e => (string?)e.Attribute("class") == type && e.Name.LocalName != "DisplayBinding");
		Assert.True(ExtensionDisplayBinding.IsDocumentEditor(typeof(TestDocumentEditor)));
		Assert.False(ExtensionDisplayBinding.IsDocumentEditor(typeof(ConstrainedCommand)));
	}

	// dotnet new template folders: a Template codon with the folder relative to the add-in folder.
	[Contribution]
	public static OpenDevelop.Extensibility.Documents.Templates GeneratorTemplates { get; } = new("generatorTests.templates", @"Templates\Items");

	[Fact]
	public void Templates_BecomeTemplateCodons()
	{
		XElement addIn = Generate();
		XElement template = Assert.Single(addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.TemplatesPath).Elements("Template"));
		Assert.Equal(("generatorTests.templates", "Templates/Items"), ((string?)template.Attribute("id"), (string?)template.Attribute("path")));
		// The path is the one the IDE's template discovery reads.
		Assert.Equal(AddInManifestGenerator.TemplatesPath, ICSharpCode.SharpDevelop.Templates.TemplateDiscoveryService.ExtensionTemplatesPath);
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.Templates("x", "../outside"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.Templates("x", "/abs"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.Templates(" ", "Templates"));
	}

	// A custom tool: a CustomTool codon under its generator name.
	[Contribution]
	public sealed class TestCustomTool : OpenDevelop.Extensibility.Workspaces.CustomTool
	{
		public override OpenDevelop.Extensibility.Workspaces.CustomToolConfiguration CustomToolConfiguration => new("GeneratorTestsGenerator", ".gt5");

		public override Task<OpenDevelop.Extensibility.Workspaces.CustomToolOutput> GenerateAsync(OpenDevelop.Extensibility.Workspaces.CustomToolInput input, CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void CustomTools_BecomeCustomToolCodons()
	{
		XElement addIn = Generate();
		XElement tool = Assert.Single(addIn.Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.CustomToolsPath).Elements("CustomTool"));
		Assert.Equal(("GeneratorTestsGenerator", typeof(TestCustomTool).FullName, @"\.(gt5)$"),
			((string?)tool.Attribute("id"), (string?)tool.Attribute("class"), (string?)tool.Attribute("fileNamePattern")));
		Assert.True(ExtensionCustomTool.IsCustomTool(typeof(TestCustomTool)));
		Assert.False(ExtensionCustomTool.IsCustomTool(typeof(ConstrainedCommand)));
		// The path is the one the IDE's custom tool service reads.
		string service = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "Src", "Project", "CustomTool.cs"));
		Assert.Contains("\"" + AddInManifestGenerator.CustomToolsPath + "\"", service);
	}

	[Contribution]
	public sealed class TestProjectLauncher : OpenDevelop.Extensibility.Workspaces.ProjectLauncher
	{
		public override OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration ProjectLauncherConfiguration => new("Some.Package", "Some.Sdk");

		public override Task<bool> LaunchAsync(OpenDevelop.Extensibility.Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Contribution]
	public sealed class TestProfileLauncher : OpenDevelop.Extensibility.Workspaces.ProjectLauncher
	{
		public override OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration ProjectLauncherConfiguration
			=> OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration.ForLaunchProfiles("Docker", "Other");

		public override Task<bool> LaunchAsync(OpenDevelop.Extensibility.Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void ProjectLaunchers_OfLaunchProfiles_BecomeCodons_ForThoseKinds()
	{
		XElement codon = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.ProjectLaunchersPath).Elements("ProjectLauncher"),
			c => (string?)c.Attribute("class") == typeof(TestProfileLauncher).FullName);
		Assert.Equal((null, "Docker;Other"), ((string?)codon.Attribute("packagesOrSdks"), (string?)codon.Attribute("launchProfiles")));

		string directory = Directory.CreateTempSubdirectory("launch-profiles").FullName;
		try {
			Directory.CreateDirectory(Path.Combine(directory, "Properties"));
			File.WriteAllText(ICSharpCode.SharpDevelop.Project.LaunchSettingsProfile.GetPath(directory),
				"""{"profiles":{"In a container":{"commandName":"docker"},"IIS":{"commandName":"IISExpress"},"App":{"commandName":"Project"}}}""");
			var profiles = ICSharpCode.SharpDevelop.Project.LaunchSettingsProfile.LoadAll(directory, new[] { "Docker", "Other" });
			// The IDE's own first, so that a project starts here until the user chooses otherwise.
			Assert.Equal(new[] { ("App", true), ("In a container", false) }, profiles.Select(p => (p.Name, p.IsProject)));
			var launcher = new ExtensionProjectLauncher(() => typeof(TestProfileLauncher), null, (string?)codon.Attribute("launchProfiles"));
			Assert.False(launcher.StartsProfile(profiles[0]));
			Assert.True(launcher.StartsProfile(profiles[1]));
			Assert.False(launcher.StartsProfile(null));
			Assert.False(launcher.AppliesTo(ProjectFileFacts.Parse(XDocument.Parse("<Project Sdk='Docker' />"))));
			Assert.True(ICSharpCode.SharpDevelop.Project.LaunchTargetModel.ShouldShow(new[] { "net11.0" }, profiles));
			Assert.False(ICSharpCode.SharpDevelop.Project.LaunchTargetModel.ShouldShow(new[] { "net11.0" }, profiles.Take(1).ToArray()));
		} finally {
			Directory.Delete(directory, true);
		}
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration.ForLaunchProfiles("project"));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration.ForLaunchProfiles());
	}

	[Fact]
	public void ProjectLaunchers_BecomeCodons_ForTheProjectsWithTheirPackagesOrSdks()
	{
		Assert.Equal(ExtensionProjectLauncher.AddInPath, AddInManifestGenerator.ProjectLaunchersPath);
		XElement codon = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.ProjectLaunchersPath).Elements("ProjectLauncher"),
			c => (string?)c.Attribute("class") == typeof(TestProjectLauncher).FullName);
		Assert.Equal((typeof(TestProjectLauncher).FullName, "Some.Package;Some.Sdk"), ((string?)codon.Attribute("class"), (string?)codon.Attribute("packagesOrSdks")));

		var launcher = new ExtensionProjectLauncher(() => typeof(TestProjectLauncher), (string?)codon.Attribute("packagesOrSdks"));
		bool Applies(string project) => launcher.AppliesTo(ProjectFileFacts.Parse(XDocument.Parse(project)));
		Assert.True(Applies("<Project Sdk='Microsoft.NET.Sdk'><ItemGroup><PackageReference Include='some.package' Version='1' /></ItemGroup></Project>"));
		Assert.True(Applies("<Project Sdk='Some.Sdk/13.0.1' />"));
		Assert.True(Applies("<Project Sdk='Microsoft.NET.Sdk'><Sdk Name='Some.Sdk' Version='9.0.0' /></Project>"));
		Assert.False(Applies("<Project Sdk='Microsoft.NET.Sdk'><ItemGroup><PackageReference Include='Some.Package.More' /></ItemGroup></Project>"));
		Assert.False(Applies("<Project />"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration());
	}

	[Contribution]
	public sealed class TestTestProvider : OpenDevelop.Extensibility.Testing.TestProvider
	{
		public override OpenDevelop.Extensibility.Testing.TestProviderConfiguration TestProviderConfiguration => new("gentest", ".gtproj", ".gt2proj") {
			FolderMarkers = ["gt.toml", "gt.ini"],
		};

		public override Task<IReadOnlyList<OpenDevelop.Extensibility.Testing.TestItem>> DiscoverTestsAsync(OpenDevelop.Extensibility.Testing.TestDiscoveryContext context, CancellationToken cancellationToken)
			=> throw new NotSupportedException();

		public override Task RunTestsAsync(OpenDevelop.Extensibility.Testing.TestRunContext context, CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void FolderProjectFiles_ReachTheProjectBindingDescriptor()
	{
		// A project language contribution needs in-process hosting, which this assembly's extension has not: the codon is
		// written here as the generator writes it (sdk, sdkmarkers), and the Python and Node add-ins' journeys cover the rest.
		var folderProject = new OpenDevelop.Extensibility.Projects.FolderProjectFile("Gen.Folder.Sdk", "gen.toml", "gen.json");
		var codon = new XElement("ProjectBinding", new XAttribute("sdk", folderProject.Sdk), new XAttribute("sdkmarkers", string.Join(";", folderProject.Markers)));
		var descriptor = new ICSharpCode.SharpDevelop.Project.ProjectBindingDescriptor(new ICSharpCode.Core.Codon(null, "ProjectBinding",
			new ICSharpCode.Core.Properties { ["id"] = "GenFolder", ["projectfileextension"] = ".gfproj", ["sdk"] = (string?)codon.Attribute("sdk"), ["sdkmarkers"] = (string?)codon.Attribute("sdkmarkers") },
			Array.Empty<ICSharpCode.Core.ICondition>()));
		Assert.Equal("Gen.Folder.Sdk", descriptor.Sdk);
		Assert.Equal(["gen.toml", "gen.json"], descriptor.SdkMarkers);
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.FolderProjectFile("Gen.Sdk"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Projects.FolderProjectFile("Gen\"Sdk", "gen.toml"));
	}

	[Fact]
	public void TestProviders_BecomeCodons_ForTheirProjectExtensions()
	{
		Assert.Equal(ExtensionTestProvider.AddInPath, AddInManifestGenerator.TestProvidersPath);
		XElement codon = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.TestProvidersPath).Elements("TestProvider"));
		Assert.Equal((typeof(TestTestProvider).FullName, "gentest", ".gtproj;.gt2proj", "gt.toml;gt.ini"),
			((string?)codon.Attribute("class"), (string?)codon.Attribute("displayName"), (string?)codon.Attribute("projectExtensions"), (string?)codon.Attribute("folderMarkers")));

		var provider = new ExtensionTestProvider(() => typeof(TestTestProvider), (string?)codon.Attribute("displayName"), (string?)codon.Attribute("projectExtensions"),
			(string?)codon.Attribute("folderMarkers"));
		// A folder workspace is the provider's when its top level has a marker.
		string folder = Directory.CreateTempSubdirectory("od-testprovider-").FullName;
		try {
			Assert.False(provider.AppliesToFolder(folder));
			Directory.CreateDirectory(Path.Combine(folder, "sub"));
			File.WriteAllText(Path.Combine(folder, "sub", "gt.toml"), "");
			Assert.False(provider.AppliesToFolder(folder));
			File.WriteAllText(Path.Combine(folder, "gt.ini"), "");
			Assert.True(provider.AppliesToFolder(folder));
			Assert.False(new ExtensionTestProvider(() => typeof(TestTestProvider), "gentest", ".gtproj").AppliesToFolder(folder));
		} finally {
			Directory.Delete(folder, true);
		}
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Testing.TestProviderConfiguration("x", ".p") { FolderMarkers = ["a/b.toml"] });
		Assert.True(provider.AppliesTo("/p/A.GTPROJ"));
		Assert.True(provider.AppliesTo("/p/A.gt2proj"));
		Assert.False(provider.AppliesTo("/p/A.csproj"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Testing.TestProviderConfiguration("x"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Testing.TestProviderConfiguration("x", "pyproj"));
		// The pad's add-in finds the providers under that path.
		string addin = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "ICSharpCode.SharpDevelop.addin"));
		Assert.Contains("name=\"TestProvider\"", addin);
	}

	[Contribution]
	public sealed class TestFileRunner : OpenDevelop.Extensibility.Shell.FileRunner
	{
		public override OpenDevelop.Extensibility.Shell.FileRunnerConfiguration FileRunnerConfiguration => new(".odrun", ".odr2");

		public override Task StartAsync(OpenDevelop.Extensibility.Shell.FileRunContext context, CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void FileRunners_BecomeCodons_ForTheirExtensions()
	{
		Assert.Equal(ICSharpCode.SharpDevelop.Project.ExtensionFileRunner.AddInPath, AddInManifestGenerator.FileRunnersPath);
		XElement codon = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.FileRunnersPath).Elements("FileRunner"));
		Assert.Equal((typeof(TestFileRunner).FullName, ".odrun;.odr2"), ((string?)codon.Attribute("class"), (string?)codon.Attribute("extensions")));
		string manifest = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "ICSharpCode.SharpDevelop.addin"));
		Assert.Contains("<Doozer name=\"FileRunner\" class=\"" + typeof(ICSharpCode.SharpDevelop.Project.FileRunnerDoozer).FullName + "\"/>", manifest);

		var runner = new ICSharpCode.SharpDevelop.Project.ExtensionFileRunner(() => typeof(TestFileRunner), (string?)codon.Attribute("extensions"));
		Assert.True(runner.CanRun("/w/A.ODRUN"));
		Assert.False(runner.CanRun("/w/a.odrun.txt"));
		Assert.False(runner.CanRun("/w/odrun"));
		foreach (string[] wrong in new[] { Array.Empty<string>(), new[] { "ps1" }, new[] { "." }, new[] { ".a;.b" }, new[] { ".a/b" } })
			Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Shell.FileRunnerConfiguration(wrong));
	}

	[Contribution]
	public sealed class TestDebugConfigurationProvider : OpenDevelop.Extensibility.Shell.DebugConfigurationProvider
	{
		public override OpenDevelop.Extensibility.Shell.DebugConfigurationProviderConfiguration DebugConfigurationProviderConfiguration => new("firefox", "od-test");

		public override Task LaunchAsync(OpenDevelop.Extensibility.Shell.DebugConfigurationContext context, CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void DebugConfigurationProviders_BecomeCodons_ForTheirLaunchJsonTypes()
	{
		Assert.Equal(ICSharpCode.SharpDevelop.Debugging.ExtensionDebugConfigurationProvider.AddInPath, AddInManifestGenerator.DebugConfigurationProvidersPath);
		XElement codon = Assert.Single(Generate().Elements("Path").Where(p => (string?)p.Attribute("name") == AddInManifestGenerator.DebugConfigurationProvidersPath).Elements("DebugConfigurationProvider"));
		Assert.Equal((typeof(TestDebugConfigurationProvider).FullName, "firefox;od-test"), ((string?)codon.Attribute("class"), (string?)codon.Attribute("types")));
		// The IDE's doozer of that codon name.
		string manifest = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Main", "Base", "Project", "ICSharpCode.SharpDevelop.addin"));
		Assert.Contains("<Doozer name=\"DebugConfigurationProvider\" class=\"" + typeof(ICSharpCode.SharpDevelop.Debugging.DebugConfigurationProviderDoozer).FullName + "\"/>", manifest);

		var provider = new ICSharpCode.SharpDevelop.Debugging.ExtensionDebugConfigurationProvider(() => typeof(TestDebugConfigurationProvider), (string?)codon.Attribute("types"));
		ICSharpCode.SharpDevelop.Project.LaunchConfiguration Entry(string? type)
			=> new("x", type!, "launch", null!, [], [], null!, new System.Collections.Generic.Dictionary<string, string>(), null!, null!, null!, 0);
		Assert.True(provider.CanDebug(Entry("od-test")));
		Assert.False(provider.CanDebug(Entry("Firefox")));
		Assert.False(provider.CanDebug(Entry(null)));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Shell.DebugConfigurationProviderConfiguration());
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Shell.DebugConfigurationProviderConfiguration("a;b"));
	}

	[Theory]
	[InlineData("/p/Settings.settings", "", ".Designer.cs", "/p/Settings.Designer.cs")]
	[InlineData("/p/Settings.settings", "Settings.Designer.cs", ".Designer.cs", "/p/Settings.Designer.cs")]
	[InlineData("/p/Settings.settings", "Old.Designer.vb", ".Designer.cs", "/p/Settings.Designer.cs")]
	[InlineData("/p/a.b.settings", "Custom.Designer.cs", ".Designer.cs", "/p/Custom.Designer.cs")]
	[InlineData("/p/Settings.settings", "../../etc/Evil.Designer.cs", ".Designer.cs", "/p/Evil.Designer.cs")]
	[InlineData("/p/Settings.settings", "..\\x\\Evil.Designer.cs", ".Designer.cs", "/p/Evil.Designer.cs")]
	public void CustomToolOutput_IsWrittenBesideItsInput(string input, string lastGenOutput, string suffix, string expected)
		=> Assert.Equal(expected.Replace('/', Path.DirectorySeparatorChar), ExtensionCustomTool.GetOutputFileName(input.Replace('/', Path.DirectorySeparatorChar), lastGenOutput, suffix));

	[Theory]
	[InlineData("/p/P.csproj", null, ".cs")]
	[InlineData("/p/P.vbproj", "", ".vb")]
	[InlineData("/p/P.fsproj", null, ".fs")]
	[InlineData("/p/P.csproj", "vb", ".vb")]
	[InlineData("/p/P.csproj", ".cs", ".cs")]
	[InlineData("/p/P.proj", null, "")]
	[InlineData("/p/P.sln", null, "")]
	public void CustomToolInput_NamesTheProjectsCodeFileExtension(string project, string? codeDom, string expected)
		=> Assert.Equal(expected, ExtensionCustomTool.GetCodeFileExtension(project, codeDom!));

	[Fact]
	public void CustomToolFailure_ListsEachTemplateErrorAtItsPlace()
	{
		string input = Path.Combine(Path.GetTempPath(), "p", "Broken.tt");
		var errors = ExtensionCustomTool.ParseErrors(
			"Broken.tt(2,10): error: Invalid expression term ';'\r\n" + input + "(5,1): warning: Unused directive\nnot an error line", input);
		Assert.Equal(2, errors.Count);
		Assert.Equal(new ExtensionCustomTool.CustomToolError(input, 2, 10, "Invalid expression term ';'", false), errors[0]);
		Assert.Equal(new ExtensionCustomTool.CustomToolError(input, 5, 1, "Unused directive", true), errors[1]);
	}

	[Fact]
	public void CustomToolFailure_WithoutAPlace_IsOneErrorOnTheInput()
	{
		string input = Path.Combine(Path.GetTempPath(), "p", "Broken.tt");
		var error = Assert.Single(ExtensionCustomTool.ParseErrors("The template could not be processed.", input));
		Assert.Equal(new ExtensionCustomTool.CustomToolError(input, 0, 0, "The template could not be processed.", false), error);
	}

	[Fact]
	public void CustomToolFailure_MessageIsTheToolsOwn()
	{
		var inner = new InvalidOperationException("Broken.tt(2,10): error: Invalid expression term ';'");
		Assert.Equal(inner.Message, ExtensionCustomTool.GetFailureMessage(new AggregateException(inner)));
		Assert.Equal(inner.Message, ExtensionCustomTool.GetFailureMessage(new System.Reflection.TargetInvocationException(inner)));
	}

	[Fact]
	public void CustomTool_RejectsInvalidDeclarations()
	{
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Workspaces.CustomToolConfiguration("Bad Name"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Workspaces.CustomToolConfiguration("Ok", "settings"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Workspaces.CustomToolOutput("../x.cs", "").Validate());
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Workspaces.CustomToolOutput(".Designer.cs", null!).Validate());
		new OpenDevelop.Extensibility.Workspaces.CustomToolOutput(".Designer.cs", "").Validate();
	}

	[Fact]
	public void FileType_RejectsInvalidDeclarations()
	{
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.FileType("a.b", "A", "tt"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.FileType("a.b", "A"));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Documents.FileType("", "A", ".tt"));
	}

	static string RepositoryRoot()
	{
		string root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Repository root not found from " + AppContext.BaseDirectory);
		return root;
	}

	[Fact]
	public void TheIdesOwnCommands_AreGeneratedFromItsAssembly_AndImportItFromTheIde()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(ICSharpCode.SharpDevelop.Extensibility.ShellExtension).Assembly, isHostAssembly: true).Root!;
		Assert.Equal(":ICSharpCode.SharpDevelop", (string?)Assert.Single(addIn.Element("Runtime")!.Elements("Import")).Attribute("assembly"));
		Assert.Equal("OpenDevelop.Shell", (string?)addIn.Element("Manifest")!.Element("Identity")!.Attribute("name"));

		// A command is in one manifest only: what is ported has left the hand-written ones.
		string[] generated = addIn.Descendants().Where(e => e.Name.LocalName is "MenuItem" or "ToolbarItem").Select(e => (string?)e.Attribute("class")).OfType<string>().Distinct().ToArray();
		Assert.Contains(typeof(ICSharpCode.SharpDevelop.Editor.Commands.InsertGuidCommand).FullName, generated);
		var written = XDocument.Load(Path.Combine(RepositoryRoot(), "src/Main/Base/Project/ICSharpCode.SharpDevelop.addin")).Descendants().Select(e => (string?)e.Attribute("class"));
		Assert.DoesNotContain(written, c => generated.Contains(c));
	}

	[Fact]
	public void TheIdesOwnPages_KeepTheirIdsAndOrder()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(ICSharpCode.SharpDevelop.Extensibility.ShellExtension).Assembly, isHostAssembly: true).Root!;
		string[] Ids(string path) => addIn.Elements("Path").Single(p => (string)p.Attribute("name")! == path).Descendants()
			.Select(e => (string?)e.Attribute("id")).OfType<string>().ToArray();
		Assert.Equal(new[] { "SelectCulture", "SelectStyle", "TaskListOptions", "OutputWindowOptions", "ProjectAndSolutionOptions", "DotNetSdkOptions", "PreviewFeatures" },
			Ids(AddInManifestGenerator.OptionsPath(OptionsCategory.General)));
		Assert.Equal(new[] { "CodeCompletion", "ExtensionClassificationColors" }, Ids(AddInManifestGenerator.OptionsPath(OptionsCategory.TextEditor)));
		// The portable library behavior wraps the one that offers the conversion; only one of them applies to a project.
		Assert.Equal(new[] { "PortableLibraryProjectBehavior", "ConvertToPortableLibraryProjectBehavior" },
			Ids(AddInManifestGenerator.ProjectBehaviorsPath).Select(id => id.Split('.').Last()));
		// The path the PortableLibrary template names.
		Assert.Contains("CheckPortableLibraryInstalled", Ids("/SharpDevelop/BackendBindings/TemplateCommands"));
	}

	[Fact]
	public void HostContributions_TakeAnId_AnOrder_AnInsertPosition_AndAPadAShortcut()
	{
		// An extension of its own: only one that runs in the IDE's process may contribute host classes.
		var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("PlacedContributions", new[] {
			Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
				using OpenDevelop.Extensibility;
				using OpenDevelop.Extensibility.Commands;
				using OpenDevelop.Extensibility.ToolWindows;
				[Contribution]
				public sealed class PlacedExtension : Extension
				{
					public override ExtensionConfiguration ExtensionConfiguration => new() {
						RequiresInProcessHosting = true,
						Metadata = new("Placed", new System.Version(1, 0), "Me", "Placed", "Placed pads"),
					};
				}
				public class PadClass { }
				public static class Placed
				{
					[Contribution]
					public static HostContribution A { get; } = HostContribution.Pad(typeof(PadClass), "A", ToolWindowPlacement.Left).WithId("PlacedA").WithOrder(20);
					[Contribution]
					public static HostContribution B { get; } = HostContribution.Pad(typeof(PadClass), "B", ToolWindowPlacement.Left)
						.WithId("PlacedB").WithOrder(10).WithInsertPosition("ErrorList", "SideBar").WithShortcut(new CommandShortcut(ModifierKey.None, "F4"));
				}
				""", cancellationToken: TestContext.Current.CancellationToken) },
			((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p)),
			new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
		using var image = new MemoryStream();
		var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
		Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
		XElement addIn = AddInManifestGenerator.Generate(System.Reflection.Assembly.Load(image.ToArray())).Root!;
		XElement[] pads = addIn.Elements("Path").Single(p => (string)p.Attribute("name")! == AddInManifestGenerator.PadsPath).Elements("Pad").ToArray();
		Assert.Equal(new[] { "PlacedB", "PlacedA" }, pads.Select(p => (string)p.Attribute("id")!));
		Assert.Equal(("ErrorList", "SideBar", "F4"), ((string?)pads[0].Attribute("insertbefore"), (string?)pads[0].Attribute("insertafter"), (string?)pads[0].Attribute("shortcut")));
		Assert.Null(pads[1].Attribute("insertbefore") ?? pads[1].Attribute("insertafter") ?? pads[1].Attribute("shortcut"));

		// Each returns a changed copy.
		var panel = HostContribution.OptionsPanel(typeof(HostClass), "Panel", OptionsCategory.Tools);
		Assert.Equal(("X", (string?)null), (panel.WithId("X").Id, panel.Id));
		Assert.Throws<ArgumentException>(() => panel.WithId("a/b"));
		Assert.Throws<ArgumentException>(() => panel.WithInsertPosition());
		Assert.Throws<InvalidOperationException>(() => panel.WithShortcut(new CommandShortcut(ModifierKey.None, "F4")));
		Assert.Throws<InvalidOperationException>(() => HostContribution.ProjectTemplateCommand(typeof(HostClass), "/A/B").WithId("C"));
	}

	[Fact]
	public void ItemId_Priority_AndPath_PlaceACommandPerMenu()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(ICSharpCode.SharpDevelop.Extensibility.ShellExtension).Assembly, isHostAssembly: true).Root!;
		string[] Ids(string path) => addIn.Elements("Path").Single(p => (string)p.Attribute("name")! == path)
			.Descendants().Where(e => e.Name.LocalName is "MenuItem" or "ToolbarItem").Select(e => (string)e.Attribute("id")!).ToArray();
		// An item keeps the id other add-ins anchor on, and each placement's priority orders it there.
		Assert.Equal(new[] { "Reloadfile", "Save", "SaveAs", "SaveAll", "Exit" }, Ids("/SharpDevelop/Workbench/MainMenu/File"));
		Assert.Equal(new[] { "NewFile", "Solution" }, Ids("/SharpDevelop/Workbench/MainMenu/File/New"));
		Assert.Equal(new[] { "NewFile", "OpenFile", "Project", "Save", "SaveAll" }, Ids("/SharpDevelop/Workbench/ToolBar/Standard"));

		CommandPlacement placement = CommandPlacement.AtPath("/A/B", isToolBar: true).WithInsertPosition(insertAfter: "X").WithPriority(7);
		Assert.Equal(("/A/B", true, "X", (ushort?)7), (placement.AddInTreePath, placement.IsToolBar, placement.InsertAfter, placement.Priority));
		Assert.Equal((ushort?)7, placement.WithInsertPosition(insertBefore: "Y").Priority);
		Assert.Throws<ArgumentException>(() => CommandPlacement.AtPath("A/B"));
		Assert.Throws<ArgumentException>(() => CommandPlacement.AtPath("/A/"));
	}

	[Fact]
	public void PlacementVisibleWhen_HidesTheCommandThereOnly()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(ICSharpCode.SharpDevelop.Extensibility.ShellExtension).Assembly, isHostAssembly: true).Root!;
		// The keys of the conditions that hide (rather than disable) the item in this menu or toolbar.
		string[] HiddenBy(string path, string id) => addIn.Elements("Path").Single(p => (string)p.Attribute("name")! == path)
			.Descendants().Single(e => (string?)e.Attribute("id") == id).Ancestors("ComplexCondition").Where(c => (string)c.Attribute("action")! == "Exclude")
			.SelectMany(c => c.Elements().First().DescendantsAndSelf("Condition")).Select(c => (string?)c.Attribute("key")).OfType<string>().Distinct().ToArray();
		Assert.Contains("OpenDevelop.HotReloadSupported", HiddenBy("/SharpDevelop/Workbench/ToolBar/Debug", "StartHotReload"));
		Assert.Empty(HiddenBy("/SharpDevelop/Workbench/MainMenu/Debug", "StartHotReload"));

		ActivationConstraint constraint = ActivationConstraint.SolutionState(SolutionState.Exists);
		Assert.Same(constraint, CommandPlacement.AtPath("/A/B").WithVisibleWhen(constraint).WithPriority(1).VisibleWhen);
		Assert.Throws<ArgumentNullException>(() => CommandPlacement.AtPath("/A/B").WithVisibleWhen(null!));
	}

	[Theory]
	[InlineData("&1 a_b && c", "_1 a__b & c")]
	public void MenuLabels_MarkTheAccessKeyAndEscapeTheRest(string label, string header)
		=> Assert.Equal(header, ICSharpCode.Core.Presentation.MenuService.ConvertLabel(label));

	[Fact]
	public void AddInImports_BecomePreloadedDependenciesAndImportsOfTheirCopies()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(AddInManifestGeneratorTests).Assembly, null,
			new[] { "ICSharpCode.AspNetCore/ICSharpCode.AspNetCore.dll", "Other.AddIn/Other.dll" }).Root!;
		Assert.Equal(new[] { (ExtensibilityContract.AddInIdentity, (string?)null), ("ICSharpCode.AspNetCore", "true"), ("Other.AddIn", "true") },
			addIn.Element("Manifest")!.Elements("Dependency").Select(d => ((string)d.Attribute("addin")!, (string?)d.Attribute("requirePreload"))).ToArray());
		// The other add-ins' assemblies come first, in the order given, so their identity is bound before the extension's.
		string[] imports = addIn.Element("Runtime")!.Elements("Import").Select(i => (string)i.Attribute("assembly")!).ToArray();
		Assert.Equal(new[] { "$ICSharpCode.AspNetCore/ICSharpCode.AspNetCore.dll", "$Other.AddIn/Other.dll", typeof(AddInManifestGeneratorTests).Assembly.GetName().Name + ".dll" }, imports.Take(3));
		Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.Generate(typeof(AddInManifestGeneratorTests).Assembly, null, new[] { "NoSlash.dll" }));
	}

	[Fact]
	public void Manifest_DependsOnTheContractVersion_ThatTheIdeDeclares()
	{
		XElement dependency = Assert.Single(Generate().Element("Manifest")!.Elements("Dependency"));
		Assert.Equal((ExtensibilityContract.AddInIdentity, "1.3-1.2147483647"), ((string?)dependency.Attribute("addin"), (string?)dependency.Attribute("version")));

		// The IDE's own manifest declares the same contract version.
		string root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root)!;
		XElement ide = XDocument.Load(Path.Combine(root, "src", "Main", "Base", "Project", "ICSharpCode.SharpDevelop.addin")).Root!;
		XElement identity = Assert.Single(ide.Element("Manifest")!.Elements("Identity"), i => (string?)i.Attribute("name") == ExtensibilityContract.AddInIdentity);
		Assert.Equal(ExtensibilityContract.Version, Version.Parse((string)identity.Attribute("version")!));

		// The add-in manager's own check: same major, at least the minor built against.
		var properties = new ICSharpCode.Core.Properties();
		properties.Set("addin", ExtensibilityContract.AddInIdentity);
		properties.Set("version", "1.3-1.2147483647");
		var reference = ICSharpCode.Core.AddInReference.Create(properties, root);
		bool Runs(string ide) => reference.Check(new System.Collections.Generic.Dictionary<string, Version> { [ExtensibilityContract.AddInIdentity] = Version.Parse(ide) }, out _);
		Assert.False(Runs("1.2"));
		Assert.True(Runs("1.3"));
		Assert.True(Runs("1.9"));
		Assert.False(Runs("2.0"));
		Assert.EndsWith("(>= 1.3 && < 2.0)", new ICSharpCode.AddInManager2.Model.AddInDependency(reference).ToString());

		// An extension built against the version before still loads.
		properties.Set("version", "1.2-1.2147483647");
		Assert.True(ICSharpCode.Core.AddInReference.Create(properties, root)
			.Check(new System.Collections.Generic.Dictionary<string, Version> { [ExtensibilityContract.AddInIdentity] = ExtensibilityContract.Version }, out _));
	}

	[Fact]
	public void FeatureFlags_AreListedForThePreviewFeaturesPage_NotAmongTheSettings()
	{
		XElement addIn = Generate();
		XElement flag = Assert.Single(Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == FeatureFlagsPanel.Path).Elements(), e => (string?)e.Attribute("id") == "generatorTests.preview");
		Assert.Equal(("String", "${res:GeneratorTests.Preview}", "Try it", "true"),
			(flag.Name.LocalName, (string?)flag.Attribute("text"), (string?)flag.Attribute("description"), (string?)flag.Attribute("requiresRestart")));
		Assert.DoesNotContain(addIn.Descendants("OptionPanel"), p => ((string?)p.Attribute("extensionSettings"))?.Contains("generatorTests.preview") == true);
	}

	[Fact]
	public void Settings_BecomeOneOptionsPage_ThatTheIdePanelReadsBack()
	{
		XElement options = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Dialogs/OptionsDialog");
		// The extension's own settings page; an ExternalSettingsProvider's page carries settings too.
		XElement panel = Assert.Single(options.Elements("OptionPanel"), e => e.Attribute("extensionSettings") != null && e.Attribute("externalSettingsProvider") == null);
		string name = typeof(AddInManifestGeneratorTests).Assembly.GetName().Name!;
		Assert.Equal((name + ".Settings", name), ((string?)panel.Attribute("id"), (string?)panel.Attribute("label")));
		Assert.Null(panel.Attribute("class"));

		// Other test classes in this assembly declare settings too; this test checks its own.
		var settings = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)panel.Attribute("extensionSettings")!)!
			.Where(s => s.Id.StartsWith("generatorTests.", StringComparison.Ordinal)).ToArray();
		var rules = Assert.Single(settings, s => s.Id == "generatorTests.rules");
		Assert.Equal(("generatorTests.rules", ExtensionSettingsPanel.ObjectArrayKind, """[{"pattern":"*.cs","weight":1}]""", (bool?)true), (rules.Id, rules.Kind, rules.Default, rules.UniqueItems));
		Assert.Equal(new[] {
			new ExtensionSettingsPanel.SettingDescription("pattern", ExtensionSettingsPanel.StringKind, "${res:GeneratorTests.Pattern}", "*") { MaxStringLength = 40, Description = "Glob", Example = "*.md", Uniqueness = "caseSensitive" },
			new ExtensionSettingsPanel.SettingDescription("weight", ExtensionSettingsPanel.IntegerKind, "Weight", "1", 0) { ReadOnly = true, EnvironmentVariableDefault = "OD_GENERATOR_TESTS_WEIGHT" },
		}, rules.ItemProperties);
		Assert.Equal(((int?)1, (int?)5, (bool?)false, (bool?)null, (bool?)false, (bool?)true), (rules.MinArrayLength, rules.MaxArrayLength, rules.AllowAdditions, rules.AllowRemovals, rules.AllowItemEditing, rules.ItemsAreOrdered));
		Assert.Equal("weight", rules.InitialFocusProperty);
		settings = settings.Where(s => s != rules).ToArray();
		Assert.Equal(new[] {
			new ExtensionSettingsPanel.SettingDescription("generatorTests.flag", ExtensionSettingsPanel.BooleanKind, "A flag", "True"),
			new ExtensionSettingsPanel.SettingDescription("generatorTests.limit", ExtensionSettingsPanel.IntegerKind, "A limit", "7", 1, 99),
			new ExtensionSettingsPanel.SettingDescription("generatorTests.name", ExtensionSettingsPanel.StringKind, "A name", "x"),
		}, settings.Take(3));
		var style = settings[3];
		Assert.Equal(("generatorTests.style", ExtensionSettingsPanel.EnumKind, "A style", "double"), (style.Id, style.Kind, style.DisplayName, style.Default));
		Assert.Equal(new[] { new ExtensionSettingsPanel.SettingChoice("single", "Single quotes"), new ExtensionSettingsPanel.SettingChoice("double", "${res:GeneratorTests.Double}") }, style.Choices);
		Assert.Null(style.Category);
		var timeout = settings[4];
		Assert.Equal(("generatorTests.timeout", ExtensionSettingsPanel.DecimalKind, "2.5", 0.1m, (decimal?)null), (timeout.Id, timeout.Kind, timeout.Default, timeout.DecimalMinimum, timeout.DecimalMaximum));
		var token = settings[5];
		Assert.Equal(("generatorTests.token", ExtensionSettingsPanel.StringKind, "", "secret"), (token.Id, token.Kind, token.Default, token.Format));
		Assert.Equal(OpenDevelop.Extensibility.Settings.SettingRule.Equal("generatorTests.flag", true).ToJson(), token.VisibleWhen);
		Assert.Equal(OpenDevelop.Extensibility.Settings.SettingRule.NotEqual("generatorTests.name", "").ToJson(), token.EnabledWhen);
		Assert.Null(settings[0].VisibleWhen);
		Assert.Equal(new[] {
			new ExtensionSettingsPanel.SettingMessageDescription("${res:GeneratorTests.TokenNote}", "info", null),
			new ExtensionSettingsPanel.SettingMessageDescription("Kept in plain text", "warning", OpenDevelop.Extensibility.Settings.SettingRule.Equal("generatorTests.flag", false).ToJson()),
		}, token.Messages);
		Assert.Null(settings[0].Messages);
		var units = settings[6];
		Assert.Equal(("generatorTests.units", ExtensionSettingsPanel.EnumArrayKind, "[\"pt\"]"), (units.Id, units.Kind, units.Default));
		Assert.Equal(new[] { new ExtensionSettingsPanel.SettingChoice("px", "Pixels"), new ExtensionSettingsPanel.SettingChoice("pt", "${res:GeneratorTests.Points}") }, units.Choices);
		Assert.True(units.ToleratesInvalidValues);
		var urls = settings[7];
		Assert.Equal(("generatorTests.urls", ExtensionSettingsPanel.StringArrayKind, "[\"a\",\"b\"]", (int?)null, (int?)200, (bool?)true), (urls.Id, urls.Kind, urls.Default, urls.MinStringLength, urls.MaxStringLength, urls.UniqueItems));
		Assert.Null(urls.Format);
		Assert.Null(urls.Example);
		Assert.Equal(((int?)null, (int?)null, (bool?)null, (bool?)null, (bool?)null, (bool?)null), (urls.MinArrayLength, urls.MaxArrayLength, urls.AllowAdditions, urls.AllowRemovals, urls.AllowItemEditing, urls.ItemsAreOrdered));
		var when = settings[8];
		Assert.Equal(("generatorTests.when", ExtensionSettingsPanel.StringArrayKind, "[\"2026-01-01\"]", "date", (bool?)null), (when.Id, when.Kind, when.Default, when.Format, when.UniqueItems));
		Assert.Equal(new[] { "generatorTests.early", "generatorTests.late" }, settings.Skip(9).Select(s => s.Id));
		Assert.Equal(new[] { "Generator", "${res:GeneratorTests.Early}" }, settings[9].Category);
		Assert.Equal("${res:GeneratorTests.EarlyHelp}", settings[9].Description);
		Assert.Equal(new[] { "Generator", "Late" }, settings[10].Category);
		Assert.Null(settings[10].Description);
		Assert.Equal(11, settings.Length);
	}

	// Options pages with the extension's own content: one at the top level, two under a shared category.
	[Contribution]
	public sealed class TopOptionsPage : OpenDevelop.Extensibility.Settings.OptionsPage
	{
		public override OpenDevelop.Extensibility.Settings.OptionsPageConfiguration OptionsPageConfiguration => new("Top Page");

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Contribution]
	public sealed class FirstCategoryPage : OpenDevelop.Extensibility.Settings.OptionsPage
	{
		public override OpenDevelop.Extensibility.Settings.OptionsPageConfiguration OptionsPageConfiguration => new("First") { Category = "${res:Some.Category}" };

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Contribution]
	public sealed class SecondCategoryPage : OpenDevelop.Extensibility.Settings.OptionsPage
	{
		public override OpenDevelop.Extensibility.Settings.OptionsPageConfiguration OptionsPageConfiguration => new("Second") { Category = "${res:Some.Category}" };

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Contribution]
	public sealed class LaterEditorPage : OpenDevelop.Extensibility.Settings.OptionsPage
	{
		public override OpenDevelop.Extensibility.Settings.OptionsPageConfiguration OptionsPageConfiguration => new("Later") {
			ParentCategory = OpenDevelop.Extensibility.Settings.KnownSettingCategories.TextEditor, Order = 2,
		};

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Contribution]
	public sealed class SoonerEditorProvider : OpenDevelop.Extensibility.Settings.ExternalSettingsProvider
	{
		public override OpenDevelop.Extensibility.Settings.ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("sooner", "Sooner",
			OpenDevelop.Extensibility.Settings.KnownSettingCategories.TextEditor, Array.Empty<OpenDevelop.Extensibility.Settings.ExternalSetting>()) { Order = 1 };
	}

	[Fact]
	public void OptionsPages_UnderAKnownCategory_JoinTheIdesOwnNode_InTheirOrder()
	{
		XElement path = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == AddInManifestGenerator.OptionsPath(OptionsCategory.TextEditor));
		string?[] ids = path.Elements("OptionPanel").Select(e => (string?)e.Attribute("id")).ToArray();
		int sooner = Array.IndexOf(ids, typeof(SoonerEditorProvider).FullName), later = Array.IndexOf(ids, typeof(LaterEditorPage).FullName);
		Assert.True(sooner >= 0 && later > sooner, string.Join(", ", ids));
	}

	[Fact]
	public void OptionsPages_BecomeExtensionOptionPanels_GroupedByCategory_AndAreNotPads()
	{
		XElement addIn = Generate();
		XElement options = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Dialogs/OptionsDialog");
		XElement top = Assert.Single(options.Elements("OptionPanel"), e => (string?)e.Attribute("class") == typeof(TopOptionsPage).FullName);
		Assert.Equal(("Top Page", "true"), ((string?)top.Attribute("label"), (string?)top.Attribute("extensionOptionsPage")));
		XElement category = Assert.Single(options.Elements("OptionPanel"), e => (string?)e.Attribute("label") == "${res:Some.Category}");
		string name = typeof(AddInManifestGeneratorTests).Assembly.GetName().Name!;
		Assert.Equal(name + ".Options.res_Some.Category", (string?)category.Attribute("id"));
		Assert.Null(category.Attribute("class"));
		Assert.Equal(new[] { typeof(FirstCategoryPage).FullName, typeof(SecondCategoryPage).FullName },
			category.Elements("OptionPanel").Select(e => (string?)e.Attribute("class")).OrderBy(c => c, StringComparer.Ordinal).ToArray());
		Assert.DoesNotContain(addIn.Descendants("Pad"), p => ((string?)p.Attribute("class") ?? "").EndsWith("Page", StringComparison.Ordinal));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Settings.OptionsPageConfiguration(" "));
	}

	static XElement Generate() => AddInManifestGenerator.Generate(typeof(AddInManifestGeneratorTests).Assembly).Root!;

	// The item a command's own placement made: not a child of the ListedMenu/ListedToolbar contributions.
	static XElement Item<T>(XElement addIn) =>
		addIn.Descendants("MenuItem").Single(i => (string?)i.Attribute("class") == typeof(T).FullName && !IsListed(i));

	static bool IsListed(XElement item) => item.Ancestors().Any(a => ((string?)a.Attribute("id"))?.EndsWith(".ListedMenu") == true
		|| ((string?)a.Attribute("name"))?.EndsWith(".ListedToolbar") == true);

	[Fact]
	public void InstallationTargetOperatingSystems_BecomeTheNamesTheAddInTreeCompares()
	{
		Assert.Null(AddInManifestGenerator.SupportedOperatingSystemsValue(null));
		Assert.Equal("windows", AddInManifestGenerator.SupportedOperatingSystemsValue(OperatingSystems.Windows));
		Assert.Equal("windows macos linux", AddInManifestGenerator.SupportedOperatingSystemsValue(OperatingSystems.Linux | OperatingSystems.Windows | OperatingSystems.MacOS));
		Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.SupportedOperatingSystemsValue(OperatingSystems.None));
		// The generator and the add-in tree share no assembly, so the attribute name and each value are checked here.
		Assert.Equal(ICSharpCode.Core.AddIn.SupportedOperatingSystemsAttribute, AddInManifestGenerator.SupportedOperatingSystemsAttribute);
		Assert.True(ICSharpCode.Core.AddIn.SupportsOperatingSystem(AddInManifestGenerator.SupportedOperatingSystemsValue(OperatingSystems.MacOS), "macos"));
		Assert.True(ICSharpCode.Core.AddIn.SupportsOperatingSystem(AddInManifestGenerator.SupportedOperatingSystemsValue(OperatingSystems.Linux), "linux"));
		Assert.False(ICSharpCode.Core.AddIn.SupportsOperatingSystem(AddInManifestGenerator.SupportedOperatingSystemsValue(OperatingSystems.Windows), "linux"));
		// The names the ExtensionClientContext condition reports for the same systems.
		Assert.Contains(ICSharpCode.Core.AddIn.CurrentOperatingSystem, new[] { "windows", "macos", "linux" });
	}

	[Fact]
	public void Manifest_ImportsTheAssembly_AndFallsBackToItsNameWithoutExtensionMetadata()
	{
		XElement addIn = Generate();
		string name = typeof(AddInManifestGeneratorTests).Assembly.GetName().Name!;
		Assert.Equal("AddIn", addIn.Name.LocalName);
		Assert.Equal(name, (string?)addIn.Element("Manifest")!.Element("Identity")!.Attribute("name"));
		Assert.Equal(name + ".dll", (string?)addIn.Element("Runtime")!.Element("Import")!.Attribute("assembly"));
	}

	// The Tools menu ends with Options after its LastSeparator: an item that names no position goes above it, not after.
	[Fact]
	public void Manifest_PutsATools_MenuItemWithoutAPosition_AboveOptions()
	{
		XElement item = Item<ExtensionCommandFactoryTests.RecordingCommand>(Generate());
		Assert.Equal(("LastSeparator", "Separator2"), ((string?)item.Attribute("insertbefore"), (string?)item.Attribute("insertafter")));
	}

	[Fact]
	public void Manifest_PlacesEachContributedCommandAsAMenuItem_OnlyForContributions()
	{
		XElement addIn = Generate();
		var path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/MainMenu/Tools");
		Assert.Equal(2, path.Descendants("MenuItem").Count());

		XElement item = Item<ExtensionCommandFactoryTests.RecordingCommand>(addIn);
		string type = typeof(ExtensionCommandFactoryTests.RecordingCommand).FullName!;
		Assert.Equal(type, (string?)item.Attribute("id"));
		Assert.Equal("Record", (string?)item.Attribute("label"));
		// No constraints: only the conditions that read the command's run-time state wrap it.
		Assert.Same(path, item.Parent!.Parent!.Parent);
		Assert.Equal(
			$"<And><Not><Condition name=\"ExtensionCommandState\" command=\"{type}\" state=\"Enabled\" value=\"False\" /></Not></And>",
			item.Parent.Element("And")!.ToString(SaveOptions.DisableFormatting));
		Assert.Equal(
			$"<And><Not><Condition name=\"ExtensionCommandState\" command=\"{type}\" state=\"Visible\" value=\"False\" /></Not></And>",
			item.Parent.Parent.Element("And")!.ToString(SaveOptions.DisableFormatting));
		// ThrowingCommand has no [Contribution] and must not appear.
		Assert.DoesNotContain(addIn.Descendants("MenuItem"), i => ((string?)i.Attribute("class"))?.EndsWith("ThrowingCommand") == true);
	}

	[Fact]
	public void Manifest_CarriesShortcutAndIcon_InTheFormTheIdeParses()
	{
		XElement addIn = Generate();
		XElement constrained = Item<ConstrainedCommand>(addIn);
		string shortcut = (string)constrained.Attribute("shortcut")!;
		Assert.Equal("Control|Shift|K, Control|D8; Alt|F8", shortcut);
		Assert.True(ICSharpCode.Core.Presentation.ShortcutGesture.TryParseList(shortcut, out var gestures));
		Assert.Equal(2, gestures!.Count);
		Assert.Equal((System.Windows.Input.Key.F8, System.Windows.Input.ModifierKeys.Alt), (gestures[1].First.Key, gestures[1].First.Modifiers));
		var gesture = gestures[0];
		Assert.True(gesture.IsChord);
		Assert.Equal((System.Windows.Input.Key.K, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift),
			(gesture.First.Key, gesture.First.Modifiers));
		Assert.Equal((System.Windows.Input.Key.D8, System.Windows.Input.ModifierKeys.Control), (gesture.Second.Key, gesture.Second.Modifiers));
		Assert.Equal("Icons.16x16.FindIcon", (string?)constrained.Attribute("icon"));
		// Neither attribute is written when not configured.
		XElement plain = Item<ExtensionCommandFactoryTests.RecordingCommand>(addIn);
		Assert.Null(plain.Attribute("shortcut"));
		Assert.Null(plain.Attribute("icon"));
		Assert.Equal(("Constrained", "Constrained tip"), ((string?)constrained.Attribute("label"), (string?)constrained.Attribute("tooltip")));
		Assert.Null(plain.Attribute("tooltip"));
		Assert.Throws<ArgumentException>(() => new CommandShortcut(ModifierKey.Control, "Ctrl+R"));
		Assert.Equal("Alt|F8", new CommandShortcut(ModifierKey.Alt, "F8").ToString());
		// Shortcut is Shortcuts with one entry; both at once is a declaration error.
		Assert.Equal("F5", Assert.Single(new CommandConfiguration("x") { Shortcut = new CommandShortcut(ModifierKey.None, "F5") }.EffectiveShortcuts).Key);
		Assert.Throws<InvalidOperationException>(() => new CommandConfiguration("x") {
			Shortcut = new CommandShortcut(ModifierKey.None, "F5"), Shortcuts = [new CommandShortcut(ModifierKey.None, "F6")] }.EffectiveShortcuts);
	}

	[Fact]
	public void Manifest_PlacesAToolBarCommandAsAToolbarItem_WithItsIconAndConditions()
	{
		XElement addIn = Generate();
		var path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/ToolBar/Standard");
		XElement button = Assert.Single(path.Descendants("ToolbarItem"));
		Assert.Equal(typeof(ConstrainedCommand).FullName, (string?)button.Attribute("class"));
		Assert.Equal("Constrained tip", (string?)button.Attribute("tooltip"));
		Assert.Equal("Icons.16x16.FindIcon", (string?)button.Attribute("icon"));
		// Only the first placement (the menu item) carries the shortcut.
		Assert.Null(button.Attribute("shortcut"));
		Assert.NotNull(Item<ConstrainedCommand>(addIn).Attribute("shortcut"));
		// The same conditions wrap it.
		Assert.Equal(new[] { "Disable", "Exclude" }, button.Ancestors("ComplexCondition").Select(c => (string)c.Attribute("action")!).ToArray());
	}

	[Fact]
	public void Manifest_DeclaresEachToolWindowAsAPad()
	{
		XElement pads = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/Pads");
		string type = typeof(ExtensionToolWindowTests.CounterToolWindow).FullName!;
		XElement pad = Assert.Single(pads.Elements("Pad"), p => (string?)p.Attribute("id") == type);
		Assert.Equal(type, (string?)pad.Attribute("id"));
		Assert.Equal(type, (string?)pad.Attribute("class"));
		Assert.Equal("Counter", (string?)pad.Attribute("title"));
		// Floating keeps a docking side for when the user docks it again; PadDescriptor parses the flags form.
		Assert.Equal("Right, Floating", (string?)pad.Attribute("defaultPosition"));
		Assert.Equal(ICSharpCode.SharpDevelop.DefaultPadPositions.Right | ICSharpCode.SharpDevelop.DefaultPadPositions.Floating,
			Enum.Parse<ICSharpCode.SharpDevelop.DefaultPadPositions>((string)pad.Attribute("defaultPosition")!));
	}

	// VS-style configuration: Title as a property, a dock direction, no auto-creation and a VisibleWhen constraint.
	[Contribution]
	public sealed class ConstrainedToolWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
	{
		public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new() {
			Title = "Constrained",
			Placement = OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Floating,
			DockDirection = OpenDevelop.Extensibility.ToolWindows.ToolWindowDockDirection.Top,
			AllowAutoCreation = false,
			Icon = "Icons.16x16.Console",
			Category = "Tools",
			VisibleWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
			Toolbar = new(ConstrainedToolWindowToolbar),
		};

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	// A tool window toolbar declared as in VS: a [Contribution] ToolbarConfiguration the configuration refers to.
	[Contribution]
	public static ToolbarConfiguration ConstrainedToolWindowToolbar => new("Constrained toolbar") {
		Children = [MenuChild.Command<ConstrainedCommand>(), MenuChild.Separator, MenuChild.Group(MenuChild.Command<ConstrainedCommand>())],
	};

	[Fact]
	public void ToolWindowToolbar_GoesUnderThePadsToolbarPath_AndIsNotAlsoAMainWindowToolbar()
	{
		XElement addIn = Generate();
		string path = ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad.ToolBarPath(typeof(ConstrainedToolWindow));
		Assert.Equal("/SharpDevelop/Pads/" + typeof(AddInManifestGeneratorTests).FullName + ".ConstrainedToolWindow/ToolBar", path);
		XElement toolbar = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == path);
		static string Describe(XElement e) {
			while (e.Name == "ComplexCondition")
				e = e.Elements().Last();
			return (string?)e.Attribute("type") == "Separator" ? "-" : ((string)e.Attribute("class")!).Split('.', '+').Last();
		}
		Assert.Equal(new[] { "ConstrainedCommand", "-", "ConstrainedCommand" }, toolbar.Elements().Select(Describe).ToArray());
		Assert.Equal(3, toolbar.Descendants("ToolbarItem").Count());
		Assert.Empty(toolbar.Descendants("MenuItem"));
		Assert.DoesNotContain(addIn.Elements("Path"), p => ((string?)p.Attribute("name"))!.EndsWith(".ConstrainedToolWindowToolbar", StringComparison.Ordinal));
		// A toolbar not referred to by a tool window still becomes a main-window toolbar.
		Assert.Contains(addIn.Elements("Path"), p => ((string?)p.Attribute("name"))!.EndsWith(".ListedToolbar", StringComparison.Ordinal));
	}

	// A tool window whose toolbar sits on its left edge (VS's ToolWindowToolbar.Placement).
	[Contribution]
	public sealed class LeftToolbarToolWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
	{
		public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new() {
			Title = "Left toolbar",
			Toolbar = new(new ToolbarConfiguration("Left toolbar") { Children = [MenuChild.Command<ConstrainedCommand>()] }) {
				Placement = OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement.Left,
			},
		};

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void ToolWindowToolbar_Placement_PicksTheEdgesPath()
	{
		XElement addIn = Generate();
		string left = ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad.ToolBarPath(typeof(LeftToolbarToolWindow), System.Windows.Controls.Dock.Left);
		Assert.Equal("/SharpDevelop/Pads/" + typeof(AddInManifestGeneratorTests).FullName + ".LeftToolbarToolWindow/LeftToolBar", left);
		Assert.Equal(left, CommandPlacement.PadToolBar(typeof(AddInManifestGeneratorTests).FullName + ".LeftToolbarToolWindow", OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement.Left).AddInTreePath);
		XElement toolbar = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == left);
		Assert.Single(toolbar.Descendants("ToolbarItem"));
		Assert.DoesNotContain(addIn.Elements("Path"), p => (string?)p.Attribute("name") == ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad.ToolBarPath(typeof(LeftToolbarToolWindow)));
		Assert.Equal(CommandPlacement.PadToolBar("X").AddInTreePath, CommandPlacement.PadToolBar("X", OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement.Top).AddInTreePath);
		Assert.Equal("/SharpDevelop/Pads/X/RightToolBar", CommandPlacement.PadToolBar("X", OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement.Right).AddInTreePath);
		Assert.Equal("/SharpDevelop/Pads/X/BottomToolBar", CommandPlacement.PadToolBar("X", OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement.Bottom).AddInTreePath);
		Assert.Throws<ArgumentOutOfRangeException>(() => CommandPlacement.PadToolBar("X", (OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement)9));
	}

	[Fact]
	public void ToolWindowConfiguration_DockDirectionAutoCreationAndVisibleWhen_ReachThePad()
	{
		XElement pads = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/Pads");
		XElement pad = Assert.Single(pads.Descendants("Pad"), p => (string?)p.Attribute("id") == typeof(ConstrainedToolWindow).FullName);
		Assert.Equal("Constrained", (string?)pad.Attribute("title"));
		Assert.Equal(("Icons.16x16.Console", "Tools"), ((string?)pad.Attribute("icon"), (string?)pad.Attribute("category")));
		Assert.Equal("Top, Floating, Hidden", (string?)pad.Attribute("defaultPosition"));
		Assert.Equal(ICSharpCode.SharpDevelop.DefaultPadPositions.Top | ICSharpCode.SharpDevelop.DefaultPadPositions.Floating | ICSharpCode.SharpDevelop.DefaultPadPositions.Hidden,
			Enum.Parse<ICSharpCode.SharpDevelop.DefaultPadPositions>((string)pad.Attribute("defaultPosition")!));
		Assert.Equal("dynamic", (string?)pad.Attribute("visibleWhen"));
		XElement condition = pad.Parent!;
		Assert.Equal(("ComplexCondition", "Exclude"), (condition.Name.LocalName, (string?)condition.Attribute("action")));
	}

	// Docked beside VS's Error List (a well-known GUID) and beside another tool window of the extension (its type GUID).
	[Contribution]
	public sealed class BesideErrorListToolWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
	{
		public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new() {
			Title = "Beside errors",
			Placement = OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DockedTo(new Guid("d78612c7-9962-4b83-95d9-268046dad23a")),
			DockDirection = OpenDevelop.Extensibility.ToolWindows.ToolWindowDockDirection.Bottom,
		};

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Contribution]
	public sealed class BesideConstrainedToolWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
	{
		public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new() {
			Title = "Beside constrained",
			Placement = typeof(ConstrainedToolWindow).GUID,
		};

		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException();
	}

	[Fact]
	public void ToolWindowPlacement_DockedTo_NamesThePadToShareAPaneWith()
	{
		var errors = new Guid("d78612c7-9962-4b83-95d9-268046dad23a");
		Assert.Equal(OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DockedTo(errors), (OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement)errors);
		Assert.NotEqual(OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DockedTo(errors), OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DockedTo(Guid.NewGuid()));
		Assert.Equal(errors, OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DockedTo(errors).DockedToWindow);
		Assert.Null(OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Right.DockedToWindow);
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DockedTo(Guid.Empty));

		XElement pads = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/Pads");
		XElement beside = Assert.Single(pads.Descendants("Pad"), p => (string?)p.Attribute("id") == typeof(BesideErrorListToolWindow).FullName);
		// The pad's class, and the side it docks on when that pad is not shown.
		Assert.Equal(("ICSharpCode.SharpDevelop.Gui.ErrorListPad", "Bottom"), ((string?)beside.Attribute("dockedTo"), (string?)beside.Attribute("defaultPosition")));
		XElement own = Assert.Single(pads.Descendants("Pad"), p => (string?)p.Attribute("id") == typeof(BesideConstrainedToolWindow).FullName);
		Assert.Equal((typeof(ConstrainedToolWindow).FullName, "Right"), ((string?)own.Attribute("dockedTo"), (string?)own.Attribute("defaultPosition")));
		Assert.Null(Assert.Single(pads.Descendants("Pad"), p => (string?)p.Attribute("id") == typeof(ConstrainedToolWindow).FullName).Attribute("dockedTo"));
	}

	sealed class FixedCondition : ICSharpCode.Core.ICondition
	{
		public bool Holds;
		public string Name => "Fixed";
		public ICSharpCode.Core.ConditionFailedAction Action { get; set; } = ICSharpCode.Core.ConditionFailedAction.Exclude;
		public bool IsValid(object parameter) => Holds;
	}

	[Fact]
	public void PadDescriptor_IsVisibleNow_FollowsItsVisibleWhenConditions()
	{
		var pad = new ICSharpCode.SharpDevelop.PadDescriptor(typeof(ConstrainedToolWindow), "Constrained", "");
		Assert.True(pad.IsVisibleNow(null!));
		var condition = new FixedCondition();
		pad.VisibleWhen = new[] { condition };
		Assert.False(pad.IsVisibleNow(null!));
		condition.Holds = true;
		Assert.True(pad.IsVisibleNow(null!));
	}

	[Fact]
	public void Manifest_ListsCommandsToRunWhenNothingIsLoaded_AsClassCodons()
	{
		XElement addIn = Generate();
		XElement path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Workbench/AutostartNothingLoaded");
		XElement item = Assert.Single(path.Elements("Class"));
		Assert.Equal(typeof(ConstrainedCommand).FullName, (string?)item.Attribute("class"));
	}

	[Fact]
	public void Manifest_ListsCommandsToRunAtStartup_WhereTheIdeRunsThemAfterTheWindowRenders()
	{
		XElement addIn = Generate();
		XElement path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/OpenDevelop/Extensibility/Startup");
		// A contributed text view listener is activated there too, after the commands.
		Assert.Equal(new[] { typeof(ConstrainedCommand).FullName, typeof(ExtensibilityAreasTests.TextViewListener).FullName },
			path.Elements("Class").Select(c => (string?)c.Attribute("class")).ToArray());
		Assert.DoesNotContain(addIn.Elements("Path"), p => (string?)p.Attribute("name") == "/SharpDevelop/Autostart");
	}

	[Fact]
	public void Manifest_ListsADocumentToolWindow_WhereTheIdeLooksForIt_NotAsAPad()
	{
		XElement addIn = Generate();
		Assert.Equal(ICSharpCode.SharpDevelop.Extensibility.ExtensionDocumentView.DocumentWindowsPath, AddInManifestGenerator.DocumentWindowsPath);
		XElement documents = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == AddInManifestGenerator.DocumentWindowsPath);
		XElement window = Assert.Single(documents.Elements("DocumentWindow"));
		string type = typeof(ExtensionToolWindowTests.ReportToolWindow).FullName!;
		Assert.Equal((type, type, "Report"), ((string?)window.Attribute("id"), (string?)window.Attribute("class"), (string?)window.Attribute("title")));
		Assert.DoesNotContain(addIn.Descendants("Pad"), p => (string?)p.Attribute("id") == type);
	}

	[Fact]
	public void Manifest_TurnsEnabledWhenAndVisibleWhenIntoNativeConditions()
	{
		XElement item = Item<ConstrainedCommand>(Generate());

		// EnabledWhen is the innermost condition (Disable), VisibleWhen wraps it (Exclude); each holds unless the command set
		// a state of its own, which wins.
		string type = typeof(ConstrainedCommand).FullName!;
		string Overridable(string state, string constraint) =>
			$"<And><Or><Condition name=\"ExtensionCommandState\" command=\"{type}\" state=\"{state}\" value=\"True\" />"
			+ $"<And><Not><Condition name=\"ExtensionCommandState\" command=\"{type}\" state=\"{state}\" value=\"Set\" /></Not>{constraint}</And></Or></And>";
		XElement enabled = item.Parent!;
		Assert.Equal("ComplexCondition", enabled.Name.LocalName);
		Assert.Equal("Disable", (string?)enabled.Attribute("action"));
		Assert.Equal(
			Overridable("Enabled", "<And><Condition name=\"ExtensionClientContext\" key=\"Shell.ActiveEditorFileName\" pattern=\"\\.cs$\" /><Condition name=\"SolutionOpen\" /></And>"),
			enabled.Element("And")!.ToString(SaveOptions.DisableFormatting));

		XElement visible = enabled.Parent!;
		Assert.Equal("ComplexCondition", visible.Name.LocalName);
		Assert.Equal("Exclude", (string?)visible.Attribute("action"));
		Assert.Equal(
			Overridable("Visible", "<Not><Condition name=\"ExtensionClientContext\" key=\"Shell.ActiveEditorFileName\" pattern=\"\\.designer\\.cs$\" /></Not>"),
			visible.Element("And")!.ToString(SaveOptions.DisableFormatting));
		Assert.Equal("Path", visible.Parent!.Name.LocalName);
	}

	[Contribution]
	public sealed class GeneratorToggleCommand : ToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("Toggle") {
			Placements = [CommandPlacement.ContextMenu("GeneratorTests.Toggles")],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public sealed class GeneratorFlaggedToggleCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Flagged") {
			Placements = [CommandPlacement.ContextMenu("GeneratorTests.Toggles")],
			Flags = CommandFlags.CanToggle | CommandFlags.CanSelect,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Fact]
	public void Manifest_PlacesDynamicCommandAnchorsAsBuilders()
	{
		XElement owned = Assert.Single(Generate().Elements("Path"), p => (string?)p.Attribute("name") == CommandPlacement.OwnedContextMenusPath + "/GeneratorTests.Dynamic");
		string type = typeof(ExtensionCommandFactoryTests.TestAnchor).FullName!;
		// SeparatorBefore puts a separator before the anchor, at the same position.
		Assert.Equal(new[] { (type + ".Separator", "Separator", "End"), (type, "Builder", "End") },
			owned.Elements().Select(i => ((string)i.Attribute("id")!, (string)i.Attribute("type")!, (string)i.Attribute("insertbefore")!)));
		XElement builder = owned.Elements().Last();
		Assert.Equal(("MenuItem", type, "Builder", type), (builder.Name.LocalName, (string?)builder.Attribute("id"), (string?)builder.Attribute("type"), (string?)builder.Attribute("class")));
		Assert.Equal(new[] { type }, OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.DynamicCommandAnchorTypes(typeof(ExtensionCommandFactoryTests).Assembly).Select(t => t.FullName));
		Assert.Throws<ArgumentException>(() => new DynamicCommandMetadata("a/b", "x"));
		Assert.Throws<ArgumentException>(() => new DynamicCommandMetadata("", "x"));
	}

	[Fact]
	public void Manifest_ShowsToggleCommandsAsCheckBoxes()
	{
		XElement addIn = Generate();
		Assert.Equal("CheckBox", (string?)Item<GeneratorToggleCommand>(addIn).Attribute("type"));
		Assert.Equal("CheckBox", (string?)Item<GeneratorFlaggedToggleCommand>(addIn).Attribute("type"));
		Assert.Null(Item<ConstrainedCommand>(addIn).Attribute("type"));
		Assert.Equal((CommandFlags)0, CommandFlags.None);
		Assert.Equal(((CommandFlags)1, (CommandFlags)2), (CommandFlags.CanSelect, CommandFlags.CanToggle)); // VS's values
	}

	// Evaluates a generated condition the way ICSharpCode.Core does, with the constraint's own conditions all holding or
	// all failing.
	static bool Holds(XElement condition, bool constraintHolds) => condition.Name.LocalName switch {
		"And" => condition.Elements().All(e => Holds(e, constraintHolds)),
		"Or" => condition.Elements().Any(e => Holds(e, constraintHolds)),
		"Not" => !Holds(condition.Elements().Single(), constraintHolds),
		"Condition" when (string?)condition.Attribute("name") == "ExtensionCommandState" => ExtensionCommandStateConditionEvaluator.Matches(
			(string)condition.Attribute("command")!, (string)condition.Attribute("state")!, (string)condition.Attribute("value")!),
		"Condition" => constraintHolds,
		_ => throw new InvalidOperationException(condition.Name.LocalName),
	};

	[Fact]
	public void CommandStates_OverrideEnabledWhenAndVisibleWhen_UntilCleared()
	{
		XElement item = Item<ConstrainedCommand>(Generate());
		XElement enabled = item.Parent!.Element("And")!, visible = item.Parent.Parent!.Element("And")!;
		XElement unconstrained = Item<ExtensionCommandFactoryTests.RecordingCommand>(Generate()).Parent!.Element("And")!;
		string type = typeof(ConstrainedCommand).FullName!, plain = typeof(ExtensionCommandFactoryTests.RecordingCommand).FullName!;
		var Enabled = OpenDevelop.Extensibility.Hosting.CommandState.Enabled;
		try {
			// No state: the constraints decide (VisibleWhen is a Not, so it holds when its condition fails); an unconstrained
			// command is enabled.
			Assert.Equal((true, false, false, true), (Holds(enabled, true), Holds(enabled, false), Holds(visible, true), Holds(visible, false)));
			Assert.True(Holds(unconstrained, false));

			ExtensionCommandStates.Set(type, Enabled, true);
			Assert.True(Holds(enabled, false));
			Assert.False(Holds(visible, true)); // the other state is not touched
			ExtensionCommandStates.Set(type, Enabled, false);
			Assert.False(Holds(enabled, true));
			ExtensionCommandStates.Set(type, OpenDevelop.Extensibility.Hosting.CommandState.Visible, true);
			Assert.True(Holds(visible, true));
			ExtensionCommandStates.Set(plain, Enabled, false);
			Assert.False(Holds(unconstrained, true));

			ExtensionCommandStates.Set(type, Enabled, null);
			Assert.Equal((true, false), (Holds(enabled, true), Holds(enabled, false)));
			Assert.False(ExtensionCommandStateConditionEvaluator.Matches(type, "Bogus", "True"));
			Assert.False(ExtensionCommandStateConditionEvaluator.Matches("", "Enabled", "Set"));
		} finally {
			foreach (var state in Enum.GetValues<OpenDevelop.Extensibility.Hosting.CommandState>()) {
				ExtensionCommandStates.Set(type, state, null);
				ExtensionCommandStates.Set(plain, state, null);
			}
		}
	}

	[Fact]
	public void Constraints_RejectInvalidDeclarations()
	{
		Assert.ThrowsAny<ArgumentException>(() => ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, "(")); // RegexParseException
		Assert.Throws<ArgumentException>(() => ActivationConstraint.ClientContext("", "x"));
		Assert.Throws<ArgumentException>(() => ActivationConstraint.And());
	}

	[Theory]
	[InlineData(@"C:\src\a.cs", @"\.cs$", true)]
	[InlineData("/src/A.CS", @"\.cs$", true)]
	[InlineData("/src/a.vb", @"\.cs$", false)]
	[InlineData("", @"\.cs$", false)]
	public void ClientContextEvaluator_MatchesTheKeysValueCaseInsensitively(string activeFile, string pattern, bool expected)
	{
		Assert.Equal(expected, ExtensionClientContextConditionEvaluator.Matches(ClientContextKey.Shell.ActiveEditorFileName, pattern,
			key => key == ClientContextKey.Shell.ActiveEditorFileName ? activeFile : null));
		Assert.False(ExtensionClientContextConditionEvaluator.Matches("Shell.Unknown", ".*", _ => null));
	}

	[Fact]
	public void SolutionStates_MapToTheSolutionOpenConditionOrSolutionKeys()
	{
		static (ActivationConstraintKind, string?, string?) Shape(SolutionState state)
		{
			var c = ActivationConstraint.SolutionState(state);
			return (c.Kind, c.Key, c.Pattern);
		}
		Assert.Equal((ActivationConstraintKind.SolutionExists, (string?)null, (string?)null), Shape(SolutionState.Exists));
		Assert.Equal((ActivationConstraintKind.SolutionExists, (string?)null, (string?)null), Shape(SolutionState.FullyLoaded));
		Assert.Equal((ActivationConstraintKind.ClientContext, ClientContextKey.Solution.IsBuilding.Name, "^true$"), Shape(SolutionState.Building));
		Assert.Equal((ActivationConstraintKind.ClientContext, ClientContextKey.Solution.ProjectCount.Name, "^0$"), Shape(SolutionState.Empty));
		Assert.Equal((ActivationConstraintKind.ClientContext, ClientContextKey.Solution.ProjectCount.Name, "^1$"), Shape(SolutionState.SingleProject));
		var multiple = ActivationConstraint.SolutionState(SolutionState.MultipleProject);
		Assert.Equal(new[] { false, false, false, true, true, true },
			new[] { "", "0", "1", "2", "10", "123" }.Select(n => ExtensionClientContextConditionEvaluator.Matches(multiple.Key!, multiple.Pattern!, _ => n)).ToArray());
		Assert.Throws<ArgumentOutOfRangeException>(() => ActivationConstraint.SolutionState((SolutionState)99));
	}

	[Fact]
	public void ProjectAddedItem_MatchesAnyItemPath()
	{
		var constraint = ActivationConstraint.ProjectAddedItem(@"\.xaml$");
		Assert.Equal((ActivationConstraintKind.ClientContext, ClientContextKey.Project.ItemPaths.Name), (constraint.Kind, constraint.Key));
		Assert.True(ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, new[] { "/p/A.cs", null!, "/p/Main.XAML" }));
		Assert.False(ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, new[] { "/p/A.cs" }));
		Assert.False(ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, null!));
	}

	[Theory]
	[InlineData("CSharp", "CSharp;Managed", true)]
	[InlineData("csharp", "CSharp;Managed", true)]
	[InlineData("CSharp", "FSharp;Managed", false)]
	[InlineData("CSharp & !TestContainer", "CSharp;Managed;CPS", true)]
	[InlineData("CSharp & !TestContainer", "CSharp;Managed;CPS;TestContainer", false)]
	[InlineData("VB | FSharp", "FSharp;Managed", true)]
	[InlineData("(VB | FSharp) & CPS", "FSharp;Managed", false)]
	[InlineData("CSharp | VB & CPS", "CSharp", true)] // & binds tighter than |
	[InlineData("Managed", "", false)]
	[InlineData("CPS", "CPSX", false)] // a whole name, not a prefix
	public void ActiveProjectCapability_EvaluatesTheExpression_OverTheCapabilityList(string expression, string capabilities, bool expected)
	{
		Assert.Equal(expected, Evaluate(ActivationConstraint.ActiveProjectCapability(expression), capabilities));
	}

	// The same expression over the solution: one pattern per project's list, true when any project satisfies all of it.
	[Theory]
	[InlineData("CSharp", "CSharp;Managed", true)]
	[InlineData("csharp", "CSharp;Managed", true)]
	[InlineData("CSharp", "FSharp;Managed", false)]
	[InlineData("CSharp & !TestContainer", "CSharp;Managed;CPS", true)]
	[InlineData("CSharp & !TestContainer", "CSharp;Managed;CPS;TestContainer", false)]
	[InlineData("VB | FSharp", "FSharp;Managed", true)]
	[InlineData("(VB | FSharp) & CPS", "FSharp;Managed", false)]
	[InlineData("CSharp | VB & CPS", "CSharp", true)]
	[InlineData("Managed", "", false)]
	[InlineData("CPS", "CPSX", false)]
	[InlineData("!(CSharp | VB)", "FSharp", true)]
	public void SolutionHasProjectCapability_MatchesAProjectsCapabilityList(string expression, string capabilities, bool expected)
	{
		var constraint = ActivationConstraint.SolutionHasProjectCapability(expression);
		Assert.Equal((ActivationConstraintKind.ClientContext, ClientContextKey.Solution.ProjectCapabilities.Name), (constraint.Kind, constraint.Key));
		Assert.Equal(expected, ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, new[] { capabilities }));
	}

	// VS's EnvironmentVariableDefault: while nothing is stored, a set and valid variable gives the value.
	[Fact]
	public void EnvironmentVariableDefault_GivesTheValue_WhileNothingIsStored()
	{
		string variable = "OD_TEST_SETTING_" + Guid.NewGuid().ToString("N");
		var limit = OpenDevelop.Extensibility.Settings.Setting.Integer("envTests.limit", "Limit", 7, minimum: 1, maximum: 99);
		limit.EnvironmentVariableDefault = variable;
		try {
			Assert.Equal(7, limit.Parse(null));
			Environment.SetEnvironmentVariable(variable, "42");
			Assert.Equal((42, 42, 5), (limit.Parse(null), limit.Read(null).Value, limit.Parse("5")));
			Environment.SetEnvironmentVariable(variable, "not a number");
			Assert.Equal(7, limit.Parse(null));
		} finally {
			Environment.SetEnvironmentVariable(variable, null);
		}
	}

	// A setting constraint compares the stored text exactly; nothing stored is the default value.
	[Fact]
	public void SettingConstraint_MatchesTheStoredValue_OrNothingStoredForTheDefault()
	{
		var flag = OpenDevelop.Extensibility.Settings.Setting.Boolean("constraintTests.flag", "Flag", true);
		bool Holds(ActivationConstraint c, string stored) => ExtensionClientContextConditionEvaluator.Matches(c.Key!, c.Pattern!, _ => stored);
		var on = ActivationConstraint.Setting(flag, true);
		var off = ActivationConstraint.Setting(flag, false);
		Assert.Equal("Setting.constraintTests.flag", on.Key);
		Assert.Equal(new[] { true, true, false }, new[] { "", "True", "False" }.Select(v => Holds(on, v)).ToArray());
		Assert.Equal(new[] { false, false, true }, new[] { "", "True", "False" }.Select(v => Holds(off, v)).ToArray());

		var name = OpenDevelop.Extensibility.Settings.Setting.String("constraintTests.name", "Name", "x");
		var dotted = ActivationConstraint.Setting(name, "a.b");
		Assert.Equal(new[] { true, false, false, false }, new[] { "a.b", "A.B", "aXb", "" }.Select(v => Holds(dotted, v)).ToArray());
		Assert.Throws<ArgumentNullException>(() => ActivationConstraint.Setting<bool>(null!, true));
	}

	[Fact]
	public void ProjectCapability_IsAValueWithAName_ConvertingToAndFromText()
	{
		Assert.Equal("CSharp", (string)ProjectCapability.CSharp);
		Assert.Equal(ProjectCapability.CSharp, (ProjectCapability)"CSharp");
		Assert.Equal(ProjectCapability.Custom("Mine"), (ProjectCapability)"Mine");
		Assert.NotEqual(ProjectCapability.VB, ProjectCapability.CSharp);
		Assert.Throws<ArgumentException>(() => ProjectCapability.Custom(" "));
		// The names VS lists that the IDE reports keep VS's spelling; any other one is Custom.
		Assert.Equal(("VisualC", "PackageReferences", "LaunchProfiles"), (ProjectCapability.VisualC.Name, ProjectCapability.PackageReferences.Name, ProjectCapability.LaunchProfiles.Name));
		Assert.Equal(ProjectCapability.Custom("WPF"), ProjectCapability.WPF);
		Assert.True(Evaluate(ActivationConstraint.ActiveProjectCapability(ProjectCapability.CSharp), "Managed;CSharp"));
	}

	[Fact]
	public void SolutionHasProjectCapability_NeedsOneProjectToSatisfyTheWholeExpression()
	{
		var constraint = ActivationConstraint.SolutionHasProjectCapability("CSharp & TestContainer");
		Assert.False(ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, new[] { "CSharp;Managed", "VB;TestContainer" }));
		Assert.True(ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, new[] { "VB", "CSharp;TestContainer" }));
		Assert.False(ExtensionClientContextConditionEvaluator.MatchesAny(constraint.Pattern!, System.Array.Empty<string>()));
		Assert.Throws<ArgumentException>(() => ActivationConstraint.SolutionHasProjectCapability("CSharp &"));
	}

	// The constraint tree evaluated as the IDE's conditions would, with Project.Capabilities = capabilities.
	static bool Evaluate(ActivationConstraint c, string capabilities) => c.Kind switch {
		ActivationConstraintKind.ClientContext => ExtensionClientContextConditionEvaluator.Matches(c.Key!, c.Pattern!,
			k => k == ClientContextKey.Project.Capabilities ? capabilities : null),
		ActivationConstraintKind.And => c.Operands.All(o => Evaluate(o, capabilities)),
		ActivationConstraintKind.Or => c.Operands.Any(o => Evaluate(o, capabilities)),
		ActivationConstraintKind.Not => !Evaluate(c.Operands[0], capabilities),
		_ => throw new NotSupportedException(),
	};

	[Fact]
	public void EditorContentType_MatchesTheWholeLanguageId_IgnoringCase()
	{
		var constraint = ActivationConstraint.EditorContentType("C#");
		Assert.Equal((ActivationConstraintKind.ClientContext, ClientContextKey.Shell.ActiveEditorContentType.Name), (constraint.Kind, constraint.Key));
		Assert.Equal(new[] { true, true, false, false },
			new[] { "C#", "c#", "C#X", "" }.Select(v => ExtensionClientContextConditionEvaluator.Matches(constraint.Key!, constraint.Pattern!, _ => v)).ToArray());
		Assert.Throws<ArgumentException>(() => ActivationConstraint.EditorContentType(""));
	}

	[Fact]
	public void BuildPropertyConstraints_UseAKeyPerProperty()
	{
		var project = ActivationConstraint.ActiveProjectBuildProperty("OutputType", "^Exe$");
		Assert.Equal(("Project.BuildProperty.OutputType", "^Exe$"), (project.Key, project.Pattern));
		var solution = ActivationConstraint.SolutionHasProjectBuildProperty("UseWPF", "^true$");
		Assert.Equal(("Solution.ProjectBuildProperty.UseWPF", "^true$"), (solution.Key, solution.Pattern));
		Assert.True(ExtensionClientContextConditionEvaluator.MatchesAny(solution.Pattern!, new[] { "", "TRUE" }));
		Assert.Throws<ArgumentException>(() => ActivationConstraint.ActiveProjectBuildProperty("$(Bad)", ".*"));
		Assert.Throws<ArgumentException>(() => ActivationConstraint.SolutionHasProjectBuildProperty("", ".*"));
		Assert.ThrowsAny<ArgumentException>(() => ActivationConstraint.ActiveProjectBuildProperty("OutputType", "("));
	}

	[Theory]
	[InlineData("")]
	[InlineData("CSharp &")]
	[InlineData("(CSharp")]
	[InlineData("CSharp)")]
	[InlineData("CSharp VB")]
	[InlineData("C#")]
	public void ActiveProjectCapability_RejectsAnInvalidExpression(string expression)
	{
		Assert.Throws<ArgumentException>(() => ActivationConstraint.ActiveProjectCapability(expression));
	}

	[Fact]
	public void ProjectCapability_Satisfies_EvaluatesAnExpression()
	{
		Assert.True(ProjectCapability.Satisfies("CSharp & !TestContainer", new[] { "CSharp", "Managed" }));
		Assert.False(ProjectCapability.Satisfies("CSharp & !TestContainer", new[] { "CSharp", "TestContainer" }));
		Assert.True(ProjectCapability.Satisfies("VB | managed", new[] { "Managed" }));
		Assert.Throws<ArgumentException>(() => ProjectCapability.Satisfies("CSharp &", new[] { "CSharp" }));
	}

	[Fact]
	public void ProjectCapabilities_ComeFromTheLanguageSdksAndPackages()
	{
		// Every .NET project also has OpenDevelop's references and declared items; an SDK-style one packages and globs.
		string[] managed = { "AssemblyReferences", "ProjectReferences", "DeclaredSourceItems", "UserSourceItems", "OpenProjectFile", "ReferenceManagerProjects", "ReferenceManagerBrowse" };
		string[] sdk = managed.Concat(new[] { "PackageReferences", "UseFileGlobs", "DependenciesTree" }).ToArray();
		Assert.Equal(new[] { "CSharp", "Managed", "CPS", "TestContainer" }.Concat(sdk).Append("EditAndContinue"),
			new ProjectFileFacts("Microsoft.NET.Sdk", "xunit;Microsoft.NET.Test.Sdk").CapabilitiesFor("C#"));
		Assert.Equal(new[] { "FSharp", "Managed", "CPS", "AspNetCore" }.Concat(sdk),
			new ProjectFileFacts("Microsoft.NET.Sdk.Web", "").CapabilitiesFor("F#"));
		Assert.Equal(new[] { "VB", "Managed" }.Concat(managed), new ProjectFileFacts("", "").CapabilitiesFor("VB"));
		Assert.Equal(new[] { "CSharp", "Managed", "CPS", "WPF", "WindowsForms" }.Concat(sdk).Append("EditAndContinue"),
			ProjectFileFacts.Parse(System.Xml.Linq.XDocument.Parse("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><UseWPF>true</UseWPF><UseWindowsForms>True</UseWindowsForms><UseMaui>false</UseMaui></PropertyGroup></Project>")).CapabilitiesFor("C#"));
		Assert.Equal(new[] { "CSharp", "Managed", "Maui" }.Concat(managed).Append("EditAndContinue"), new ProjectFileFacts("", "", "UseMaui").CapabilitiesFor("C#"));
		Assert.Equal(new[] { "CPS", "TestContainer" }, new ProjectFileFacts("MSTest.Sdk/3.6.1", "").CapabilitiesFor("Python"));
		// An open project is asked for the properties that its packages set, as by the Unit Tests pad (xUnit v3 has no Microsoft.NET.Test.Sdk).
		Assert.Contains("TestContainer", new ProjectFileFacts("Microsoft.NET.Sdk", "xunit.v3.mtp-v2").CapabilitiesFor("C#", isTestProject: true));
		Assert.DoesNotContain("TestContainer", new ProjectFileFacts("Microsoft.NET.Sdk", "Microsoft.NET.Test.Sdk").CapabilitiesFor("C#", isTestProject: false));
		Assert.True(ProjectFileFacts.IsTestProject(name => name == "IsTestingPlatformApplication" ? "True" : ""));
		Assert.True(ProjectFileFacts.IsTestProject(name => name == "IsTestProject" ? "true" : ""));
		Assert.False(ProjectFileFacts.IsTestProject(_ => ""));
		Assert.Equal(new[] { "VisualC" }, new ProjectFileFacts("", "").CapabilitiesFor("C++"));
		Assert.Equal(new[] { "TypeScript" }, new ProjectFileFacts("", "").CapabilitiesFor("TypeScript"));
		Assert.Equal(new[] { "JavaScript" }, new ProjectFileFacts("", "").CapabilitiesFor("js"));
		Assert.Equal(new[] { "CSharp", "Managed", "CPS" }.Concat(sdk).Append("MultiTarget").Append("EditAndContinue"),
			ProjectFileFacts.Parse(System.Xml.Linq.XDocument.Parse("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0; net10.0</TargetFrameworks></PropertyGroup></Project>")).CapabilitiesFor("C#"));
		Assert.False(ProjectFileFacts.Parse(System.Xml.Linq.XDocument.Parse("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;</TargetFrameworks></PropertyGroup></Project>")).MultiTarget);
		Assert.Equal(new[] { "VB", "Managed" }.Concat(managed).Append("SharedProjectReferences"),
			ProjectFileFacts.Parse(System.Xml.Linq.XDocument.Parse("<Project><Import Project=\"..\\Shared\\Shared.projitems\" Label=\"Shared\" /></Project>")).CapabilitiesFor("VB"));
		Assert.Equal(new[] { "CSharp", "Managed" }.Concat(managed).Concat(new[] { "COMReferences", "SDKReferences" }).Append("EditAndContinue"),
			ProjectFileFacts.Parse(System.Xml.Linq.XDocument.Parse("<Project><ItemGroup><SDKReference Include=\"A\" /><COMReference Include=\"B\" /><COMReference Include=\"C\" /></ItemGroup></Project>")).CapabilitiesFor("C#"));
		string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-launch-" + Guid.NewGuid().ToString("N"));
		System.IO.Directory.CreateDirectory(System.IO.Path.Combine(folder, "Properties"));
		try {
			string projectFile = System.IO.Path.Combine(folder, "App.csproj");
			System.IO.File.WriteAllText(projectFile, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
			Assert.DoesNotContain("LaunchProfiles", ProjectFileFacts.Read(projectFile).CapabilitiesFor("C#"));
			System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "Properties", "launchSettings.json"), "{}");
			Assert.Equal(new[] { "CSharp", "Managed", "CPS" }.Concat(sdk).Append("LaunchProfiles").Append("EditAndContinue"), ProjectFileFacts.Read(projectFile).CapabilitiesFor("C#"));
			System.IO.Directory.CreateDirectory(System.IO.Path.Combine(folder, "Properties", "PublishProfiles"));
			Assert.DoesNotContain("FolderPublish", ProjectFileFacts.Read(projectFile).CapabilitiesFor("C#"));
			System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "Properties", "PublishProfiles", "Folder.pubxml"), "<Project />");
			Assert.Equal(new[] { "CSharp", "Managed", "CPS" }.Concat(sdk).Append("LaunchProfiles").Append("FolderPublish").Append("EditAndContinue"), ProjectFileFacts.Read(projectFile).CapabilitiesFor("C#"));
		} finally {
			System.IO.Directory.Delete(folder, true);
		}
	}

	// A <Path> defines its own name and, for each nested MenuItem type="Menu" (through conditions), "<path>/<id>".
	static IEnumerable<string> DefinedPaths(string path, XElement element)
	{
		yield return path;
		foreach (XElement menu in element.Descendants("MenuItem").Where(m => (string?)m.Attribute("type") == "Menu"
			&& m.Ancestors().TakeWhile(a => a != element).All(a => a.Name.LocalName != "MenuItem")))
			foreach (string nested in DefinedPaths(path + "/" + (string)menu.Attribute("id")!, menu))
				yield return nested;
	}

	// Every known placement names an AddInTree path that the IDE's own manifests populate, so a command placed there
	// shows up in a menu that is actually built (a typo would create an orphan path no menu reads).
	[Fact]
	public void KnownPlacements_NameMenuPathsTheIdeDefines()
	{
		string root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Repository root not found from " + AppContext.BaseDirectory);
		var definedPaths = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.addin", SearchOption.AllDirectories)
			.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
			.Select(f => XDocument.Load(f))
			// The IDE's own commands, whose manifest is generated.
			.Append(AddInManifestGenerator.Generate(typeof(ICSharpCode.SharpDevelop.Extensibility.ShellExtension).Assembly, isHostAssembly: true))
			.SelectMany(m => m.Descendants("Path").SelectMany(p => DefinedPaths((string)p.Attribute("name")!, p)))
			.ToHashSet(StringComparer.Ordinal);

		var placements = typeof(CommandPlacement.KnownPlacements).GetProperties()
			.Select(p => (p.Name, ((CommandPlacement)p.GetValue(null)!).AddInTreePath)).ToArray();
		Assert.True(placements.Length >= 10, "Expected the known placements, got " + placements.Length);
		// A menu no hand-written manifest defines names the source that defines it: the code that shows it, or the
		// extension (its manifest is generated) that creates it.
		string unitTesting = Path.Combine("src", "AddIns", "Analysis", "UnitTesting");
		var shownByCode = new Dictionary<string, (string File, string Declaration)>(StringComparer.Ordinal) {
			[CommandPlacement.KnownPlacements.DebuggerModuleContextMenu.AddInTreePath] = (Path.Combine("src", "AddIns", "Debugger", "Debugger.AddIn", "Pads", "LoadedModulesPadViewModel.cs"),
				"\"" + CommandPlacement.KnownPlacements.DebuggerModuleContextMenu.AddInTreePath + "\""),
			[CommandPlacement.KnownPlacements.UnitTestsToolBar.AddInTreePath] = (Path.Combine(unitTesting, "Pad", "UnitTestsPadContent.cs"),
				"\"" + CommandPlacement.KnownPlacements.UnitTestsToolBar.AddInTreePath + "\""),
			[CommandPlacement.KnownPlacements.UnitTestsContextMenu.AddInTreePath] = (Path.Combine(unitTesting, "Commands", "TestMenuAnchors.cs"),
				"DynamicMenuItem.CommandsAt(CommandPlacement.KnownPlacements.UnitTestsContextMenu)"),
			[CommandPlacement.KnownPlacements.TestMenu.AddInTreePath] = (Path.Combine(unitTesting, "UnitTestingExtension.cs"),
				"CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, \"Test\","),
		};
		Assert.Equal(CommandPlacement.KnownPlacements.AnalysisMenu.AddInTreePath + "/Test", CommandPlacement.KnownPlacements.TestMenu.AddInTreePath);
		foreach (var (path, (file, declaration)) in shownByCode)
			Assert.Contains(declaration, File.ReadAllText(Path.Combine(root, file)));
		Assert.All(placements.Where(p => !shownByCode.ContainsKey(p.AddInTreePath)),
			p => Assert.True(definedPaths.Contains(p.AddInTreePath), $"{p.Name}: no manifest under src/ defines {p.AddInTreePath}"));
	}
}
