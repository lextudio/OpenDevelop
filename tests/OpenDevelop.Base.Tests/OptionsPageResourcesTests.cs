using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The Options pages added or migrated recently use the same localized resources as the rest of
/// the IDE: English is the neutral file, with Simplified and Traditional Chinese translations.
/// </summary>
public sealed class OptionsPageResourcesTests
{
	static readonly string[] Languages = {
		"StringResources.resx", "StringResources.zh-Hans.resx", "StringResources.zh-Hant.resx"
	};

	static readonly string[] SourceFiles = {
		"src/AddIns/DisplayBindings/AvalonEdit.AddIn/Src/AvalonEditExtension.cs",
		"src/AddIns/DisplayBindings/AvalonEdit.AddIn/Src/Options/EditorOptionsPages.cs",
		"src/AddIns/DisplayBindings/FormsDesigner/Project/Src/FormsDesignerExtension.cs",
		"src/AddIns/DisplayBindings/FormsDesigner/Project/Src/Gui/OptionPanels/FormsDesignerOptionsPages.cs",
		"src/Main/Base/Project/Extensibility/ShellContributions.cs",
		"src/Main/Base/Project/ICSharpCode.SharpDevelop.addin",
		"src/Main/SharpDevelop/Extensibility/WorkbenchContributions.cs",
		"src/Main/SharpDevelop/OptionPanels/IdeThemeOptions.xaml",
		"src/Main/SharpDevelop/OptionPanels/UpdatesOptions.xaml",
		"src/Main/SharpDevelop/OptionPanels/UpdatesOptions.xaml.cs",
	};

	static readonly string[] Keys = {
		"Dialog.Options.IDEOptions.IdeTheme.Blue",
		"Dialog.Options.IDEOptions.IdeTheme.Dark",
		"Dialog.Options.IDEOptions.IdeTheme.Description",
		"Dialog.Options.IDEOptions.IdeTheme.Light",
		"Dialog.Options.IDEOptions.IdeTheme.Note",
		"Dialog.Options.IDEOptions.IdeTheme.Title",
		"Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.DarkTheme",
		"Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.Description",
		"Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.LightTheme",
		"Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.PanelName",
		"ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.AssignmentRadioButton",
		"ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.DefaultLocalizationModel",
		"ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.KeepModelCheckBox",
		"ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.PanelName",
		"ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.ReflectionRadioButton",
		"UpdatesOptions.AutoCheckWeekly",
		"UpdatesOptions.CheckFailed",
		"UpdatesOptions.CheckNow",
		"UpdatesOptions.Checking",
		"UpdatesOptions.LatestVersion",
		"UpdatesOptions.NewVersionAvailable",
		"UpdatesOptions.Updates",
	};

	[Fact]
	public void EveryExpectedKeyIsReferencedByTheOptionsUi()
	{
		string root = ProductCopyrightTests.RepositoryRoot();
		string source = string.Join("\n", SourceFiles.Select(file =>
			File.ReadAllText(Path.Combine(root, file))));
		var missing = Keys.Where(key => !source.Contains(key, StringComparison.Ordinal))
			.OrderBy(key => key, StringComparer.Ordinal)
			.ToList();
		Assert.True(missing.Count == 0,
			"The Options pages no longer reference these localized keys:" + Environment.NewLine
			+ string.Join(Environment.NewLine, missing));
	}

	[Theory]
	[InlineData("StringResources.resx")]
	[InlineData("StringResources.zh-Hans.resx")]
	[InlineData("StringResources.zh-Hant.resx")]
	public void EveryExpectedKeyExistsAndIsNotEmpty(string language)
	{
		var resources = ReadResources(language);
		var missing = Keys.Where(key => !resources.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
			.OrderBy(key => key, StringComparer.Ordinal)
			.ToList();
		Assert.True(missing.Count == 0,
			language + " is missing:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
	}

	[Theory]
	[InlineData("StringResources.zh-Hans.resx")]
	[InlineData("StringResources.zh-Hant.resx")]
	public void ChineseOptionsPagesDoNotFallBackToEnglish(string language)
	{
		var english = ReadResources("StringResources.resx");
		var chinese = ReadResources(language);
		var untranslated = Keys.Where(key => string.Equals(english[key], chinese[key], StringComparison.Ordinal))
			.OrderBy(key => key, StringComparer.Ordinal)
			.ToList();
		Assert.True(untranslated.Count == 0,
			language + " still has English text for:" + Environment.NewLine
			+ string.Join(Environment.NewLine, untranslated));
	}

	static Dictionary<string, string> ReadResources(string fileName)
	{
		string path = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "resources", fileName);
		var resources = XDocument.Load(path).Root!.Elements("data")
			.ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");
		string language = Path.GetExtension(Path.GetFileNameWithoutExtension(fileName)).TrimStart('.');
		AddStringsOf("src/AddIns/DisplayBindings/AvalonEdit.AddIn", language, resources);
		AddStringsOf("src/AddIns/DisplayBindings/FormsDesigner/Project", language, resources);
		return resources;
	}

	/// <summary>Adds the texts that an add-in brings itself, in its .vsextension folder.</summary>
	internal static void AddStringsOf(string addInProject, string language, Dictionary<string, string> resources)
	{
		string path = Path.Combine(ProductCopyrightTests.RepositoryRoot(), addInProject, ".vsextension", language, "string-resources.json");
		if (!File.Exists(path))
			return;
		foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!)
			resources[key] = value;
	}
}
