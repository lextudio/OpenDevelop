using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class PropertyPageRulesTests
{
	static string RulesDirectory()
	{
		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent) {
			string rules = Path.Combine(directory.FullName, "data", "projectrules");
			if (Directory.Exists(rules))
				return rules;
		}
		throw new DirectoryNotFoundException("data/projectrules");
	}

	[Fact]
	public void ARuleGivesItsPropertiesTypesValuesAndStorage()
	{
		var page = PropertyPageRules.Parse(XDocument.Parse("""
			<Rule Name="Sample" DisplayName="Sample page" Order="7" PageTemplate="tool" xmlns="http://schemas.microsoft.com/build/2009/properties">
			  <Rule.DataSource><DataSource Persistence="ProjectFile" HasConfigurationCondition="False" /></Rule.DataSource>
			  <Rule.Categories><Category Name="Main" DisplayName="Main things" /></Rule.Categories>
			  <EnumProperty Name="Mode" DisplayName="Mode" Category="Main" Visible="False">
			    <EnumValue Name="A" DisplayName="First" />
			    <EnumValue Name="B" />
			  </EnumProperty>
			  <StringProperty Name="Secret" ReadOnly="True">
			    <StringProperty.DataSource><DataSource Persistence="UserFile" HasConfigurationCondition="True" /></StringProperty.DataSource>
			    <StringProperty.Metadata><NameValuePair Name="SearchTerms" Value="key;token" /></StringProperty.Metadata>
			  </StringProperty>
			  <StringListProperty Name="Paths" />
			</Rule>
			"""), "/rules/Sample.xaml");

		Assert.Equal(("Sample", "Sample page", 7, "tool"), (page.Name, page.DisplayName, page.Order, page.Kind));
		Assert.Equal("Main things", Assert.Single(page.Categories).DisplayName);
		Assert.Equal(new[] { "Mode", "Secret", "Paths" }, page.Properties.Select(p => p.Name));

		var mode = page.Properties[0];
		Assert.Equal((UIPropertyType.Enum, "Main", false, true, ProjectPropertyStorage.ProjectFile), (mode.Type, mode.Category, mode.IsVisible, mode.ConfigurationIndependent, mode.Storage));
		Assert.Equal(new[] { ("A", "First"), ("B", "B") }, mode.SupportedValues.Select(v => (v.Value, v.DisplayName)));

		var secret = page.Properties[1];
		Assert.Equal((UIPropertyType.String, "Secret", true, false, ProjectPropertyStorage.UserFile, "key;token"),
			(secret.Type, secret.DisplayName, secret.IsReadOnly, secret.ConfigurationIndependent, secret.Storage, secret.SearchTerms));
		Assert.Equal(UIPropertyType.StringList, page.Properties[2].Type);
	}

	[Fact]
	public void ARuleGivesEditorsAndTheItemTypeItReads()
	{
		var page = PropertyPageRules.Parse(XDocument.Parse("""
			<Rule Name="Items" xmlns="http://schemas.microsoft.com/build/2009/properties">
			  <Rule.DataSource><DataSource Persistence="ProjectFile" ItemType="Compile" SourceType="Item" /></Rule.DataSource>
			  <StringProperty Name="Path">
			    <StringProperty.ValueEditors>
			      <ValueEditor EditorType="FilePath"><ValueEditor.Metadata><NameValuePair Name="Filter" Value="*.cs" /></ValueEditor.Metadata></ValueEditor>
			    </StringProperty.ValueEditors>
			  </StringProperty>
			</Rule>
			"""), "/rules/Items.xaml");

		Assert.Equal("Compile", page.ItemType);
		var editor = Assert.Single(Assert.Single(page.Properties).Editors);
		Assert.Equal(("FilePath", "*.cs"), (editor.Name, editor.Metadata["Filter"]));
	}

	[Fact]
	public void TheLaunchProfileRuleDescribesWhatTheIdeReads()
	{
		string file = Path.Combine(Path.GetDirectoryName(RulesDirectory())!, "launchprofilerules", "Project.xaml");
		var page = PropertyPageRules.Read(file);

		Assert.Contains(page.Properties, p => p.Name == "commandLineArgs");
		Assert.Equal("DirectoryPath", Assert.Single(page.Properties.Single(p => p.Name == "workingDirectory").Editors).Name);
		Assert.All(page.Properties, p => Assert.Contains(page.Categories, c => c.Name == p.Category));
	}

	[Fact]
	public void AnOutputGroupDescribesItsOutputs()
	{
		var root = Path.Combine(Path.GetTempPath(), "out");
		var group = new OutputGroupSnapshot("Built", new[] { Path.Combine(root, "App.dll"), Path.Combine(root, "de", "App.resources.dll") }) {
			KeyOutput = Path.Combine(root, "App.dll"),
			RootDirectory = root,
		};

		Assert.Equal(new[] { (true, "App.dll"), (false, "de/App.resources.dll") }, group.Details.Select(d => (d.IsKeyOutput, d.RootRelativeURL)));
		Assert.StartsWith("file:///", group.Details[0].DeploySourceURL);
	}

	[Fact]
	public void ADocumentThatIsNotARuleGivesNoPage()
	{
		Assert.Null(PropertyPageRules.Parse(XDocument.Parse("<Project />"), "/x.xaml"));
	}

	[Fact]
	public void TheIdesOwnRulesDescribeThePropertiesItsPagesEdit()
	{
		var pages = Directory.GetFiles(RulesDirectory(), "*.xaml").Select(PropertyPageRules.Read).OrderBy(p => p.Order).ToArray();

		Assert.Equal(new[] { "Application", "Build", "BuildEvents", "Signing", "Debug", "ReferencePaths" }, pages.Select(p => p.Name));
		Assert.All(pages, page => Assert.NotEmpty(page.Properties));
		var properties = pages.SelectMany(p => p.Properties).ToDictionary(p => p.Name);
		Assert.Equal(UIPropertyType.Enum, properties["OutputType"].Type);
		Assert.True(properties["AssemblyName"].ConfigurationIndependent);
		Assert.False(properties["OutputPath"].ConfigurationIndependent);
		Assert.Equal(ProjectPropertyStorage.UserFile, properties["ReferencePath"].Storage);
		Assert.All(properties.Values.Where(p => p.Category != null), p => Assert.Contains(pages.Single(page => page.Properties.Contains(p)).Categories, c => c.Name == p.Category));
	}
}
