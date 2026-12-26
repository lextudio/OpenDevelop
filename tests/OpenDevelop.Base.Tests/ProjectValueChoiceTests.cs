using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProjectValueChoiceTests
{
	[Theory]
	[InlineData("4", "0,4")]
	[InlineData("9999", "0,4,9999")]
	[InlineData("", "0,4")]
	public void TheProjectsValueIsAlwaysInTheList(string value, string expected)
		=> Assert.Equal(expected, string.Join(",", ProjectValueChoice.WithValue(new[] { new KeyItemPair("0", "0"), new KeyItemPair("4", "4") }, value).Select(e => e.Key)));

	[UIFact]
	public void AComboBoxShowsAnyValueAndNeverReplacesIt()
	{
		var property = new ProjectOptionPanel.ProjectProperty<string>(new ProjectOptionPanel(), "DebugType", "Full", PropertyStorageLocations.Base, true);
		var choice = new ProjectValueChoice(property, new[] { new KeyItemPair("portable", "Portable"), new KeyItemPair("full", "Full debug information") });
		var box = new ComboBox { DisplayMemberPath = "DisplayValue", SelectedValuePath = "Key", DataContext = choice };
		box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Items"));
		box.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new Binding("Selected"));
		string Shown() => (box.SelectedItem as KeyItemPair)?.DisplayValue ?? "";

		Assert.Equal(("Full debug information", "Full"), (Shown(), property.Value));
		// What another configuration says replaces the entries of the list.
		foreach (var (value, shown) in new[] { ("something", "something"), ("PORTABLE", "Portable"), ("full", "Full debug information"), ("other", "other") }) {
			property.Value = value;
			Assert.Equal((shown, value), (Shown(), property.Value));
		}
		box.SelectedIndex = 0;
		Assert.Equal("portable", property.Value, ignoreCase: true);
		box.SelectedItem = null;
		Assert.Equal("portable", property.Value, ignoreCase: true);
	}
}

public class EvaluatedOptionValueTests
{
	[Theory]
	[InlineData("OutputPath", "bin\\Debug/net11.0/", "true", "", "bin\\Debug/")]
	[InlineData("OutputPath", "bin\\Debug/net11.0/osx-arm64/", "true", "osx-arm64", "bin\\Debug/")]
	[InlineData("IntermediateOutputPath", "obj\\Debug\\net11.0\\", "true", "", "obj\\Debug\\")]
	[InlineData("OutputPath", "out/net11.0/", "false", "", "out/net11.0/")]
	[InlineData("DocumentationFile", "doc/net11.0", "true", "", "doc/net11.0")]
	public void AnOutputPathIsShownWithoutWhatTheSdkAppends(string name, string value, string append, string runtime, string expected)
		=> Assert.Equal(expected, ProjectOptionPanel.ValueToSet(new System.Collections.Generic.Dictionary<string, string> {
			[name] = value, ["TargetFramework"] = "net11.0", ["AppendTargetFrameworkToOutputPath"] = append,
			["RuntimeIdentifier"] = runtime, ["AppendRuntimeIdentifierToOutputPath"] = "true",
		}, name));
}
