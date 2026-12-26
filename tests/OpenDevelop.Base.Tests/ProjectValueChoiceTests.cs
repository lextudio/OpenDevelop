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
