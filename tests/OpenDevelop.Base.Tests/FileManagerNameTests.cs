using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The menus said "Open Folder in Explorer" on macOS and Linux too.</summary>
[Collection(ProcessWideStateCollection.Name)]
public class FileManagerNameTests
{
	[Theory]
	[InlineData("Gui.ProjectBrowser.OpenFolder", "Open Folder in ")]
	[InlineData("OpenFileTabEventHandler.FileContainingFolder", "Open containing folder in ")]
	public void TheMenu_NamesTheFileManagerOfTheSystem(string key, string start)
	{
		SD.InitializeForUnitTests();
		try {
			var texts = new Dictionary<string, string>();
			foreach (var data in System.Xml.Linq.XDocument.Load(Path.Combine(WalkthroughViewTests.Resources, "StringResources.resx")).Root!.Elements("data"))
				texts[(string)data.Attribute("name")!] = (string)data.Element("value")!;
			var strings = new ResourceServiceImpl(Path.GetTempPath(), SD.PropertyService);
			strings.RegisterNeutralStrings(new WalkthroughViewChildTests.Strings(texts));
			string name = OperatingSystem.IsWindows() ? "Explorer" : OperatingSystem.IsMacOS() ? "Finder" : "File Manager";
			Assert.Equal(start + name, strings.GetString(key + "InExplorer"));
		} finally {
			SD.TearDownForUnitTests();
		}
	}
}
