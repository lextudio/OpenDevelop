using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Keyboard page itself, without a window: choosing, adding, resetting and deleting a key scheme.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class KeyboardPageTests : IDisposable
{
	const string Build = "class:ICSharpCode.SharpDevelop.Project.Commands.Build";
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-keyboard-page-" + Guid.NewGuid().ToString("N"));
	readonly KeyBindingService service;
	string? answer;

	public KeyboardPageTests()
	{
		Directory.CreateDirectory(directory);
		service = new KeyBindingService(Path.Combine(directory, "KeyBindings.xml")) { SchemeKeysProvider = KeyBindingSchemes.KeysOf };
		KeyBindingService.SetDefault(service);
		SD.InitializeForUnitTests();
		var addIn = AddIn.Load(new AddInTreeImpl(null), new StringReader(@"
<AddIn name='Page.Test'>
  <Manifest><Identity name='Page.Test'/></Manifest>
  <Path name='/SharpDevelop/Workbench/MainMenu/Build'>
    <MenuItem id='Build' label='Build' class='ICSharpCode.SharpDevelop.Project.Commands.Build' shortcut='F8'/>
  </Path>
</AddIn>"));
		addIn.Enabled = true;
		SD.Services.RemoveService(typeof(IAddInTree));
		SD.Services.AddService(typeof(IAddInTree), StartKeyTests.Fake<IAddInTree>.Make(name => name == "get_AddIns" ? new[] { addIn } : null!));
		SD.Services.RemoveService(typeof(IResourceService));
		SD.Services.AddService(typeof(IResourceService), StartKeyTests.Fake<IResourceService>.Make(name => name == "GetString" ? "Text" : null!));
		SD.Services.RemoveService(typeof(IMessageService));
		SD.Services.AddService(typeof(IMessageService), StartKeyTests.Fake<IMessageService>.Make(name => name switch {
			"ShowInputBox" => answer!,
			"AskQuestion" => true,
			_ => null!
		}));
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		KeyBindingService.SetDefault(null);
		Directory.Delete(directory, true);
	}

	static UserControl NewPage() => (UserControl)Activator.CreateInstance(
		Type.GetType("ICSharpCode.SharpDevelop.OptionPanels.KeyboardShortcutsOptions, OpenDevelop", true)!, true)!;

	static T Part<T>(UserControl page, string name) => (T)page.FindName(name);
	static void Click(UserControl page, string name) => Part<Button>(page, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
	static void Save(UserControl page) => page.GetType().GetMethod("SaveOptions")!.Invoke(page, null);

	static string Shortcut(UserControl page)
	{
		object row = Part<ListView>(page, "commandList").Items.Cast<object>().Single(r => (string)r.GetType().GetProperty("Name")!.GetValue(r)! == "Build");
		return (string)row.GetType().GetProperty("Shortcut")!.GetValue(row)!;
	}

	static void Choose(UserControl page, string scheme)
	{
		var box = Part<ComboBox>(page, "schemeBox");
		box.SelectedItem = box.Items.Cast<ComboBoxItem>().Single(i => (string)i.Content == scheme);
	}

	[UIFact]
	public void TheUserChoosesASchemeAndAddsOne()
	{
		var page = NewPage();
		Assert.Equal(new[] { "Visual Studio", "SharpDevelop", "Rider" }, Part<ComboBox>(page, "schemeBox").Items.Cast<ComboBoxItem>().Select(i => (string)i.Content));
		Assert.Equal("Ctrl+Shift+B", Shortcut(page));
		Assert.False(Part<Button>(page, "deleteSchemeButton").IsEnabled);

		Choose(page, "Rider");
		Assert.Equal("Ctrl+F9", Shortcut(page));
		Assert.Equal(KeyBindingSchemes.VisualStudio, service.ActiveScheme); // OK writes it
		answer = "Mine";
		Click(page, "saveSchemeButton");
		Assert.Equal("Mine", (string)((ComboBoxItem)Part<ComboBox>(page, "schemeBox").SelectedItem).Content);
		Assert.True(Part<Button>(page, "deleteSchemeButton").IsEnabled);
		Save(page);
		Assert.Equal("Mine", service.ActiveScheme);

		service.SetOverride(Build, "F6");
		page = NewPage();
		Assert.Equal("F6", Shortcut(page));
		Click(page, "resetAllButton");
		Assert.Equal("Ctrl+F9", Shortcut(page));
		Click(page, "deleteSchemeButton");
		Save(page);
		Assert.Equal(KeyBindingSchemes.Rider, service.ActiveScheme);
		Assert.All(service.Schemes, s => Assert.True(s.IsBuiltIn));
	}

	[UIFact]
	public void ThePageFitsIntoTheHeightItAsksFor()
	{
		var page = NewPage();
		double height = (double)page.GetType().GetProperty("MinimumContentHeight")!.GetValue(page)!;
		page.Measure(new Size(520, height));
		page.Arrange(new Rect(0, 0, 520, height));
		page.UpdateLayout();

		var last = Part<Button>(page, "exportButton");
		Assert.True(last.ActualHeight > 0);
		Assert.InRange(last.TranslatePoint(new Point(0, last.ActualHeight), page).Y, 1, height);
		var reset = Part<Button>(page, "resetAllButton");
		Assert.InRange(reset.TranslatePoint(new Point(reset.ActualWidth, 0), page).X, 1, 520);
		Assert.True(Part<ComboBox>(page, "schemeBox").ActualWidth > 80);
	}
}
