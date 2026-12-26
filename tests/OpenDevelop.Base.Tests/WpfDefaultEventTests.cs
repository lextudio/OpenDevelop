using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The event that a double click in the WPF designer makes a handler for.</summary>
public sealed class WpfDefaultEventTests
{
	[Theory]
	[InlineData(typeof(Button), "Click")]
	[InlineData(typeof(MenuItem), "Click")]
	[InlineData(typeof(CheckBox), "Checked")]
	[InlineData(typeof(ToggleButton), "Checked")]
	[InlineData(typeof(Slider), "ValueChanged")]
	[InlineData(typeof(ProgressBar), "ValueChanged")]
	[InlineData(typeof(ListBox), "SelectionChanged")]
	[InlineData(typeof(ComboBox), "SelectionChanged")]
	[InlineData(typeof(TabControl), "SelectionChanged")]
	[InlineData(typeof(DataGrid), "SelectionChanged")]
	[InlineData(typeof(TreeView), "SelectedItemChanged")]
	[InlineData(typeof(DatePicker), "SelectedDateChanged")]
	[InlineData(typeof(Calendar), "SelectedDatesChanged")]
	[InlineData(typeof(PasswordBox), "PasswordChanged")]
	[InlineData(typeof(TextBox), "TextChanged")]
	[InlineData(typeof(RichTextBox), "TextChanged")]
	[InlineData(typeof(Grid), null)]
	[InlineData(typeof(Border), null)]
	public void IsTheOneOfTheType(Type type, string expected)
		=> Assert.Equal(expected, WpfDefaultEvent.Of(type.GetEvents().Select(item => item.Name), isRoot: false));

	[Theory]
	[InlineData(typeof(Button), true)]
	[InlineData(typeof(CheckBox), true)]
	[InlineData(typeof(ComboBox), true)]
	[InlineData(typeof(DatePicker), true)]
	[InlineData(typeof(MenuItem), false)]
	[InlineData(typeof(TextBox), false)]
	[InlineData(typeof(TextBlock), false)]
	[InlineData(typeof(Label), false)]
	[InlineData(typeof(ListBoxItem), false)]
	public void ComesBeforeTheText(Type type, bool expected)
		=> Assert.Equal(expected, WpfDefaultEvent.ComesBeforeText(type.Name, WpfDefaultEvent.Of(type.GetEvents().Select(item => item.Name), isRoot: false), isRoot: false));

	[Fact]
	public void OfTheRootIsLoaded()
		=> Assert.Equal("Loaded", WpfDefaultEvent.Of(typeof(Window).GetEvents().Select(item => item.Name), isRoot: true));
}
