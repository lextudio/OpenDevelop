using System;
using System.IO;
using System.Linq;
using System.Xml;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Internal.ExternalTool;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Tools > Notepad had its English name in every language, and outside Windows it starts another editor.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ExternalToolMenuTextTests : IDisposable
{
	public ExternalToolMenuTextTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	[Fact]
	public void TheEntryOfTheIde_HasATranslatedName_AndIsSavedAsItWas()
	{
		var document = new XmlDocument();
		document.Load(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "options", "SharpDevelop-tools.xml"));
		var tool = document.DocumentElement!.ChildNodes.OfType<XmlElement>().Select(element => new ExternalTool(element)).First();

		// The test's resources answer with the key.
		Assert.Equal(OperatingSystem.IsWindows() ? "XML.MainMenu.ToolMenu.ExternalTools.Notepad" : "Dialog.Options.IDEOptions.TextEditorOptionsText", tool.MenuText);
		var saved = tool.ToXmlElement(document);
		Assert.Equal(("Notepad", "Notepad"), (saved["MENUCOMMAND"]!.InnerText, saved["COMMAND"]!.InnerText));
	}

	[Theory]
	[InlineData("My notes", "Notepad")]
	[InlineData("Notepad", "/usr/bin/kate")]
	[InlineData("IL Dasm", "ildasm")]
	public void AnEntryOfTheUser_KeepsItsName(string name, string command)
		=> Assert.Equal(name, new ExternalTool { MenuCommand = name, Command = command }.MenuText);
}
