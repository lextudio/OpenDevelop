using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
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
		// The page shows icons. Each test has a UI thread of its own, and a cached icon belongs to the thread that loaded it.
		((System.Collections.IDictionary)typeof(ICSharpCode.Core.Presentation.PresentationResourceService)
			.GetField("imageCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!).Clear();
		var addIn = AddIn.Load(new AddInTreeImpl(null), new StringReader(@"
<AddIn name='Page.Test'>
  <Manifest><Identity name='Page.Test'/></Manifest>
  <Path name='/SharpDevelop/Workbench/MainMenu/Build'>
    <MenuItem id='Build' label='Build' class='ICSharpCode.SharpDevelop.Project.Commands.Build' shortcut='F8'/>
    <MenuItem id='Clean' label='Clean' class='ICSharpCode.SharpDevelop.Project.Commands.Clean' shortcut='Ctrl+F8'/>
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

	[Theory]
	[InlineData("Light")]
	[InlineData("Dark")]
	public void ThePageFitsInEveryLanguageAndTheme(string theme)
		=> WpfTestChild.Run("-method", "*KeyboardPageTests.EveryLanguage_Child", ("LIBREWPF_THEME", theme));

	/// <summary>At the width of the dialog's default size. For a look at the page: a folder named by OD_TEST_PICTURES.</summary>
	[UIFact]
	public void EveryLanguage_Child()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by ThePageFitsInEveryLanguageAndTheme in a fresh process.");
		string theme = Environment.GetEnvironmentVariable("LIBREWPF_THEME")!;
		using var stream = File.OpenRead(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Themes", "Theme." + theme + ".xaml"));
		var colors = (ResourceDictionary)XamlReader.Load(stream);
		SD.Services.RemoveService(typeof(IResourceService));
		SD.Services.AddService(typeof(IResourceService), AddInTestSupport.KeyEchoingResourceService.Create());
		var problems = new List<string>();
		foreach (string file in TranslatedFiles.OfTheIde().Prepend(TranslatedFiles.OfTheIde("StringResources.resx"))) {
			foreach (var text in XDocument.Load(file).Root!.Elements("data"))
				AddInTestSupport.KeyEchoingResourceService.Overrides[text.Attribute("name")!.Value] = text.Element("value")!.Value;
			string language = Path.GetFileNameWithoutExtension(file);
			var page = NewPage();
			page.Resources.MergedDictionaries.Add(colors);
			page.Foreground = (Brush)colors["Foreground"]; // the dialog's
			var size = new Size(540, 440);
			Lay(page, size);
			Picture(page, colors, theme + "-" + language + "-0");
			var list = Part<ListView>(page, "commandList");
			list.SelectedItem = list.Items[0];
			Part<TextBox>(page, "captureBox").Text = "Ctrl+Shift+B";
			list.SelectedItem = list.Items[1];
			Part<TextBox>(page, "captureBox").Text = "Ctrl+Shift+B";
			Lay(page, size);
			Picture(page, colors, theme + "-" + language + "-1");
			Assert.Same(colors["ErrorForeground"], Part<TextBlock>(page, "messageText").Foreground);
			Assert.Equal(Visibility.Visible, Part<Button>(page, "reassignButton").Visibility);
			var columns = ((GridView)list.View).Columns;
			Assert.InRange(columns.Sum(c => c.Width), list.ActualWidth * 0.85, list.ActualWidth - 10);
			foreach (string name in new[] { "saveSchemeButton", "deleteSchemeButton", "resetAllButton", "gestureSearchBox", "filterBox", "assignButton", "addButton", "removeButton", "resetButton", "reassignButton", "importButton", "exportButton" }) {
				var part = Part<FrameworkElement>(page, name);
				var end = part.TranslatePoint(new Point(part.ActualWidth, part.ActualHeight), page);
				if (part.ActualWidth < part.DesiredSize.Width - part.Margin.Left - part.Margin.Right - 0.5 || end.X > size.Width || end.Y > size.Height)
					problems.Add(language + ": " + name + " is cut off");
			}
			foreach (string name in new[] { "schemeBox", "searchBox", "captureBox" })
				if (Part<FrameworkElement>(page, name).ActualWidth < 150)
					problems.Add(language + ": " + name + " has only " + Part<FrameworkElement>(page, name).ActualWidth.ToString("0"));
		}
		Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
	}

	static void Lay(FrameworkElement element, Size size)
	{
		element.Measure(size);
		element.Arrange(new Rect(size));
		element.UpdateLayout();
	}

	static void Picture(FrameworkElement element, ResourceDictionary colors, string name)
	{
		if (Environment.GetEnvironmentVariable("OD_TEST_PICTURES") is not { Length: > 0 } folder)
			return;
		var bitmap = new RenderTargetBitmap((int)element.ActualWidth * 2, (int)element.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
		var background = new DrawingVisual();
		using (var context = background.RenderOpen())
			context.DrawRectangle((Brush)colors[SystemColors.ControlBrushKey], null, new Rect(element.RenderSize));
		bitmap.Render(background);
		bitmap.Render(element);
		using var stream = File.Create(Path.Combine(folder, name + ".png"));
		new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(stream);
	}
}
