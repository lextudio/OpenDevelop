using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The page of an add-in's settings has the add-in's text with the page's id as its name in Tools > Options, or else the add-in's name.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class OptionPageNameTests
{
	[Theory]
	[InlineData("ICSharpCode.GitAddIn", "VersionControl/GitAddIn", "zh-Hans", "Git")]
	[InlineData("ICSharpCode.DesignerCanvas", "DisplayBindings/DesignerCanvas", "zh-Hans", "设计器画布")]
	[InlineData("ICSharpCode.DesignerCanvas", "DisplayBindings/DesignerCanvas", "", "Designer Canvas")]
	[InlineData("Some.Other", null, "", "Some Other AddIn")]
	public void ASettingsPage_HasTheAddInsText(string id, string? folder, string language, string expected)
	{
		SD.InitializeForUnitTests();
		try {
			var tree = (AddInTreeImpl)SD.GetRequiredService<IAddInTree>();
			tree.Doozers.TryAdd("OptionPanel", new OptionPanelDoozer());
			var texts = folder == null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(
				Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "AddIns", folder, ".vsextension", language, "string-resources.json")))!;
			var strings = new ResourceServiceImpl(Path.GetTempPath(), SD.PropertyService);
			strings.RegisterNeutralStrings(new WalkthroughViewChildTests.Strings(texts));
			((System.ComponentModel.Design.IServiceContainer)SD.GetRequiredService<System.ComponentModel.Design.IServiceContainer>()).AddService(typeof(IResourceService), strings);
			AddIn addIn = AddIn.Load(tree, new StringReader($"""
				<AddIn name="Test"><Manifest><Identity name="Test" version="1.0" /></Manifest>
				<Path name="/Test/Options"><OptionPanel id="{id}.Settings" label="Some Other AddIn" extensionSettings="[]" /></Path></AddIn>
				"""));
			addIn.Enabled = true;
			tree.InsertAddIn(addIn);

			Assert.Equal(expected, tree.BuildItems<IOptionPanelDescriptor>("/Test/Options", null).Single().Label);
		} finally {
			SD.TearDownForUnitTests();
		}
	}
}
