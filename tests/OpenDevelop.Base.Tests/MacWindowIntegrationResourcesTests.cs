using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The macOS deep-integration option is translated like the rest of the IDE: English, Simplified and Traditional Chinese.</summary>
public sealed class MacWindowIntegrationResourcesTests
{
	static readonly string[] Languages = {
		"StringResources.resx", "StringResources.zh-Hans.resx", "StringResources.zh-Hant.resx"
	};

	static readonly string[] SourceFiles = {
		"src/Main/Base/Project/Extensibility/ShellContributions.cs",
		"src/Main/Base/Project/Src/Gui/Dialogs/OptionPanels/IDEOptions/MacWindowIntegrationPanel.xaml",
	};

	public const string Prefix = "Dialog.Options.IDEOptions.MacWindowIntegration.";

	[Fact]
	public void ThePanelUsesTheExpectedKeys()
	{
		var keys = KeysUsedByThePanel();
		foreach (string suffix in new[] { "PanelName", "GroupBox", "EnableCheckBox", "Description", "Unsupported",
			"BackdropCheckBox", "BackdropDescription", "MaterialLabel", "MaterialMica", "MaterialMicaAlt", "MaterialAcrylic", "MaterialThinAcrylic" })
			Assert.Contains(Prefix + suffix, keys);
	}

	[Theory]
	[InlineData("StringResources.resx")]
	[InlineData("StringResources.zh-Hans.resx")]
	[InlineData("StringResources.zh-Hant.resx")]
	public void EveryKeyThePanelUses_ExistsAndIsNotEmpty(string language)
	{
		var resources = ReadResources(language);
		var missing = KeysUsedByThePanel()
			.Where(key => !resources.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
			.OrderBy(key => key)
			.ToList();
		Assert.True(missing.Count == 0, language + " is missing: " + string.Join(", ", missing));
	}

	static HashSet<string> KeysUsedByThePanel()
	{
		string root = ProductCopyrightTests.RepositoryRoot();
		var keys = new HashSet<string>(StringComparer.Ordinal);
		foreach (string file in SourceFiles) {
			string text = File.ReadAllText(Path.Combine(root, file));
			foreach (Match m in Regex.Matches(text, Regex.Escape(Prefix) + @"[A-Za-z]+"))
				keys.Add(m.Value);
		}
		return keys;
	}

	static Dictionary<string, string> ReadResources(string fileName)
	{
		string path = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "resources", fileName);
		return XDocument.Load(path).Root!.Elements("data")
			.ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");
	}
}
