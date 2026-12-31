using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using Xceed.Wpf.Toolkit;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The shell's two theme dictionaries (Theme.Light.xaml, Theme.Dark.xaml) replace the framework templates of the
/// controls the IDE uses. A template that lacks a part the control expects fails only when somebody uses that
/// control, which is how an IsEditable ComboBox lost its text box (the Android SDK Manager's location box stayed
/// blank) and how the toolkit's BusyIndicator stayed white-on-white in the dark theme. The WPF checks run in a
/// child process per theme: Application/theme caches are process-wide and thread-bound, and the full suite creates
/// them on other UIFact threads.
/// </summary>
public sealed class ThemeControlTemplateTests
{
	public static TheoryData<string> Themes => new() { "Light", "Dark" };

	[Theory]
	[MemberData(nameof(Themes))]
	public void ComboBox_ShowsItsTextBoxOnlyWhenEditable_AndLimitsItsDropDown(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.ComboBox_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void BusyIndicator_UsesTheThemeTemplate_AndItsOverlayFollowsIsBusy(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.BusyIndicator_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void ListViewItem_HasAnImplicitStyleForKeyedStylesToBeBasedOn(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.ListViewItem_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void TreeViewItem_TakesItsArrowFromTheTheme(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.TreeViewItem_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void EditorLinksAndGridHeadersFollowTheTheme(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.LinksAndGridHeaders_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void TheMenuOfATextBoxFollowsTheTheme(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.TextBoxMenu_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void TheIosSigningWindowsFollowTheTheme(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.IosSigningWindows_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void ProgressBar_WithoutAKnownEndIsNotShownAsFull(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.ProgressBar_Child", ("LIBREWPF_THEME", theme));

	[Fact]
	public void ACheckedToggleButtonIsReadableInTheDarkTheme()
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.ToggleButton_Child", ("LIBREWPF_THEME", "Dark"));

	[Theory]
	[MemberData(nameof(Themes))]
	public void AToolBarShowsItsArrowOnlyWhenItHidesItems(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.ToolBarArrow_Child", ("LIBREWPF_THEME", theme));

	[Theory]
	[MemberData(nameof(Themes))]
	public void TheCheckBoxesOfAnOptionPageAreThoseOfTheTheme(string theme)
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.OptionPage_Child", ("LIBREWPF_THEME", theme));

	[Fact]
	public void BoxesHaveOneVisibleOutlineInTheDarkTheme()
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.BoxOutline_Child", ("LIBREWPF_THEME", "Dark"));

	[Fact]
	public void EveryLightKeyHasADarkCounterpart()
	{
		// Light is the framework's own look plus the shell's chrome; Dark may add overrides of its own (the property
		// grid editors, inactive selection and tooltip colours) but must restyle everything Light does. A style or
		// brush present only in Light shows up as an unreadable, half-themed control after a switch to Dark.
		var light = Keys("Light");
		var dark = Keys("Dark");

		Assert.Empty(light.Except(dark).OrderBy(k => k));
	}

	[Theory]
	[MemberData(nameof(Themes))]
	public void ASelectionWithoutTheFocusSetsItsTextColorWithItsBackground(string theme)
	{
		// The selected row's text is white on the accent colour. The row turns pale when its list loses the focus, and
		// kept the white text: unreadable in the light theme.
		XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
		var inactive = XDocument.Load(ThemePath(theme)).Descendants(presentation + "MultiTrigger")
			.Where(t => t.Descendants(presentation + "Condition").Any(c => (string?)c.Attribute("Property") == "Selector.IsSelectionActive")).ToList();
		Assert.NotEmpty(inactive);
		Assert.All(inactive, t => Assert.Contains(t.Elements(presentation + "Setter"),
			setter => (string?)setter.Attribute("Property") == "Foreground" && setter.Attribute("TargetName") == null));
	}

	[Theory]
	[InlineData("Light")]
	[InlineData("Dark")]
	public void ToolBarComboBoxesUseTheThemesComboBox(string theme)
	{
		Assert.Matches(@"x:Key=""\{x:Static ToolBar\.ComboBoxStyleKey\}""[^>]*BasedOn=""\{StaticResource \{x:Type ComboBox\}\}""",
			File.ReadAllText(ThemePath(theme)));
	}

	[Fact]
	public void XamlTakesSystemColorsFromTheTheme()
	{
		// {x:Static SystemColors.WindowBrush} is the operating system's brush; the theme replaces the one behind WindowBrushKey.
		string source = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src");
		char separator = Path.DirectorySeparatorChar;
		var offenders = new[] { "Main", "AddIns" }
			.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(source, folder), "*.xaml", SearchOption.AllDirectories))
			.Where(file => !file.Contains($"{separator}obj{separator}") && !file.Contains($"{separator}bin{separator}"))
			.Where(file => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), @"\{x:Static SystemColors\.\w+Brush\}"))
			.Select(file => Path.GetRelativePath(source, file));

		Assert.Empty(offenders);
	}

	[Fact]
	public void ListRowStylesOfTheIdeAreBasedOnTheTheme()
	{
		// A keyed or local style replaces the theme's implicit one. Without BasedOn (or a template of its own) the rows
		// silently fall back to the framework's look. The ILSpy folder is upstream code.
		XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
		XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
		string source = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src");
		char s = Path.DirectorySeparatorChar;
		int found = 0;
		var bare = new List<string>();
		foreach (string file in new[] { "Main", "AddIns" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(source, d), "*.xaml", SearchOption.AllDirectories))) {
			if (file.Contains($"{s}obj{s}") || file.Contains($"{s}bin{s}") || file.Contains($"{s}ILSpy{s}") || Path.GetFileName(file).StartsWith("Theme.", StringComparison.Ordinal))
				continue;
			string text = File.ReadAllText(file);
			if (!text.Contains("ListViewItem", StringComparison.Ordinal) && !text.Contains("ListBoxItem", StringComparison.Ordinal) && !text.Contains("TreeViewItem", StringComparison.Ordinal))
				continue;
			foreach (XElement style in XDocument.Parse(text).Descendants(presentation + "Style")) {
				string target = ((string?)style.Attribute("TargetType") ?? "").Replace("{x:Type ", "").TrimEnd('}');
				if (target is not ("ListViewItem" or "ListBoxItem" or "TreeViewItem"))
					continue;
				found++;
				if (style.Attribute("BasedOn") == null && !style.Elements(presentation + "Setter").Any(e => (string?)e.Attribute("Property") == "Template"))
					bare.Add(Path.GetRelativePath(source, file) + ": " + ((string?)style.Attribute(x + "Key") ?? target));
			}
		}
		Assert.True(found > 5, "The scan found too few styles to mean anything.");
		Assert.Empty(bare);
	}

	static string ThemePath(string theme) =>
		Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Themes", $"Theme.{theme}.xaml");

	static HashSet<string> Keys(string theme)
	{
		XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
		XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
		var keys = new HashSet<string>(StringComparer.Ordinal);
		foreach (XElement child in XDocument.Load(ThemePath(theme)).Root!.Elements()) {
			string? key = (string?)child.Attribute(x + "Key");
			if (key != null) {
				keys.Add(key);
			} else if (child.Name == presentation + "Style") {
				keys.Add("Style:" + (string?)child.Attribute("TargetType"));
			}
		}
		return keys;
	}
}

public sealed class ThemeControlTemplateChildTests
{
	[UIFact]
	public void ComboBox_Child()
	{
		string theme = ChildTheme();
		ResourceDictionary dictionary = Load(theme);
		Style style = StyleFor(dictionary, typeof(ComboBox));

		var plain = new ComboBox { Style = style, IsEditable = false };
		plain.Resources.MergedDictionaries.Add(dictionary);
		plain.ApplyTemplate();
		var plainBox = Assert.IsType<TextBox>(plain.Template.FindName("PART_EditableTextBox", plain));
		Assert.Equal(Visibility.Collapsed, plainBox.Visibility);

		var editable = new ComboBox { Style = style, IsEditable = true };
		editable.Resources.MergedDictionaries.Add(dictionary);
		editable.ApplyTemplate();
		var editableBox = Assert.IsType<TextBox>(editable.Template.FindName("PART_EditableTextBox", editable));
		Assert.Equal(Visibility.Visible, editableBox.Visibility);
		Assert.Equal(Visibility.Collapsed,
			Assert.IsType<ContentPresenter>(editable.Template.FindName("contentPresenter", editable)).Visibility);

		// A long list scrolls inside the drop-down instead of making it as high as the screen.
		var longList = new ComboBox { Style = style, MaxDropDownHeight = 150, ItemsSource = Enumerable.Range(0, 200).ToArray() };
		longList.Resources.MergedDictionaries.Add(dictionary);
		longList.ApplyTemplate();
		var dropDown = Assert.IsType<Border>(longList.Template.FindName("DropDownBorder", longList));
		dropDown.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		Assert.Equal(150, dropDown.DesiredSize.Height);

		// Short names do not make the drop-down narrower than its box.
		var wide = new ComboBox { Style = style, Width = 400, ItemsSource = new[] { "C#", "F#" } };
		wide.Resources.MergedDictionaries.Add(dictionary);
		wide.Measure(new Size(500, 100));
		wide.Arrange(new Rect(0, 0, 400, 30));
		wide.UpdateLayout();
		var wideDropDown = Assert.IsType<Border>(wide.Template.FindName("DropDownBorder", wide));
		wideDropDown.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		Assert.Equal(400, wideDropDown.DesiredSize.Width);

		// "Auto" means no limit.
		longList.MaxDropDownHeight = double.NaN;
		Assert.Equal(double.PositiveInfinity, dropDown.MaxHeight);
	}

	[UIFact]
	public void BusyIndicator_Child()
	{
		string theme = ChildTheme();
		ResourceDictionary dictionary = Load(theme);
		Style style = StyleFor(dictionary, typeof(BusyIndicator));

		var indicator = new BusyIndicator { Style = style, BusyContent = "Loading" };
		indicator.Resources.MergedDictionaries.Add(dictionary);
		indicator.ApplyTemplate();
		var overlay = Assert.IsAssignableFrom<UIElement>(indicator.Template.FindName("PART_BusyOverlay", indicator));

		indicator.IsBusy = false;
		indicator.ApplyTemplate();
		Assert.NotEqual(Visibility.Visible, overlay.Visibility);

		indicator.IsBusy = true;
		Assert.Equal(Visibility.Visible, overlay.Visibility);
	}

	[UIFact]
	public void ProgressBar_Child()
	{
		ResourceDictionary dictionary = Load(ChildTheme());
		var bar = new ProgressBar { Style = StyleFor(dictionary, typeof(ProgressBar)) };
		bar.ApplyTemplate();
		var fill = Assert.IsAssignableFrom<UIElement>(bar.Template.FindName("Indicator", bar));
		var moving = Assert.IsAssignableFrom<UIElement>(bar.Template.FindName("Animation", bar));
		Assert.Equal((Visibility.Visible, Visibility.Collapsed), (fill.Visibility, moving.Visibility));

		bar.IsIndeterminate = true;
		Assert.Equal((Visibility.Collapsed, Visibility.Visible), (fill.Visibility, moving.Visibility));
		var root = Assert.IsAssignableFrom<FrameworkElement>(bar.Template.FindName("TemplateRoot", bar));
		var states = VisualStateManager.GetVisualStateGroups(root).OfType<VisualStateGroup>().SelectMany(group => group.States.OfType<VisualState>());
		Assert.NotNull(states.Single(state => state.Name == "Indeterminate").Storyboard);
	}

	[UIFact]
	public void ListViewItem_Child()
	{
		string theme = ChildTheme();
		// SharpGridView's container style is BasedOn the implicit ListViewItem style; the lookup is deferred until the
		// first row is realized, so a missing style surfaced as a XamlParseException and unreadable rows.
		Style style = StyleFor(Load(theme), typeof(ListViewItem));

		Assert.Contains(style.Setters.OfType<Setter>(), s => s.Property == Control.ForegroundProperty);
		Assert.Contains(style.Setters.OfType<Setter>(), s => s.Property == Control.BackgroundProperty);
	}

	[UIFact]
	public void ToggleButton_Child()
	{
		ResourceDictionary theme = Load(ChildTheme());
		var toggle = new System.Windows.Controls.Primitives.ToggleButton {
			Style = StyleFor(theme, typeof(System.Windows.Controls.Primitives.ToggleButton)), IsChecked = true
		};
		toggle.Resources.MergedDictionaries.Add(theme);
		// The designers' bar sets this one; what the user sees is the brush of the template.
		toggle.Background = null;
		Assert.True(toggle.ApplyTemplate());
		var border = Assert.IsType<Border>(toggle.Template.FindName("Bd", toggle));
		Assert.Same(theme["ToolBarCheckedBackground"], border.Background);
		Assert.Same(theme["ToolBarCheckedBorder"], border.BorderBrush);
		Assert.True(Contrast(toggle.Foreground, border.Background) >= 4.5, "The contrast is too low.");
	}

	/// <summary>The contrast of WCAG.</summary>
	static double Contrast(System.Windows.Media.Brush one, System.Windows.Media.Brush other)
	{
		double a = Luminance(one), b = Luminance(other);
		return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

		static double Luminance(System.Windows.Media.Brush brush)
		{
			var color = Assert.IsType<System.Windows.Media.SolidColorBrush>(brush).Color;
			static double Part(byte value) => value / 255.0 is var part && part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
			return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);
		}
	}

	[UIFact]
	public void ToolBarArrow_Child()
	{
		ResourceDictionary theme = Load(ChildTheme());
		var bar = new ToolBar { Resources = theme, Style = StyleFor(theme, typeof(ToolBar)) };
		for (int i = 0; i < 6; i++)
			bar.Items.Add(new Button { Content = i, Width = 40 });
		foreach (var (width, hides) in new[] { (600.0, false), (120.0, true), (600.0, false) }) {
			bar.Measure(new Size(width, 40));
			bar.Arrange(new Rect(0, 0, width, 40));
			bar.UpdateLayout();
			Assert.Equal(hides, bar.HasOverflowItems);
			var arrow = Assert.IsAssignableFrom<UIElement>(bar.Template.FindName("OverflowButton", bar));
			Assert.Equal(hides ? Visibility.Visible : Visibility.Hidden, arrow.Visibility);
			// The strips of the main window have "Add or Remove Buttons" there.
			var footer = new Button();
			ICSharpCode.Core.Presentation.ToolBarOverflow.SetFooter(bar, footer);
			Assert.Equal(Visibility.Visible, arrow.Visibility);
			Assert.True(arrow.IsEnabled);
			Assert.Same(footer, Assert.IsType<ContentPresenter>(bar.Template.FindName("OverflowFooter", bar)).Content);
			ICSharpCode.Core.Presentation.ToolBarOverflow.SetFooter(bar, null);
			Assert.Equal(hides ? Visibility.Visible : Visibility.Hidden, arrow.Visibility);
		}
	}

	[UIFact]
	public void OptionPage_Child()
	{
		ResourceDictionary theme = Load(ChildTheme());
		var application = Application.Current ?? new Application();
		application.Resources.MergedDictionaries.Add(theme);
		var box = new CheckBox { Content = "A long text that does not fit into the width of the page" };
		var page = new ICSharpCode.SharpDevelop.Gui.OptionPanel { Content = box };
		page.Measure(new Size(150, 400));
		page.Arrange(new Rect(0, 0, 150, 400));
		page.UpdateLayout();

		var outline = Assert.IsType<Border>(box.Template.FindName("checkBoxBorder", box));
		Assert.Same(theme["InputBorder"], outline.BorderBrush);
		Assert.Same(theme["ControlBackground"], outline.Background);
		Assert.True(box.ActualHeight > 30, "The text is not wrapped: " + box.ActualHeight);
	}

	[UIFact]
	public void BoxOutline_Child()
	{
		ResourceDictionary theme = Load(ChildTheme());
		var inBar = new TextBox { Text = "in a tool bar" };
		var bar = new ToolBar { Items = { inBar }, Style = StyleFor(theme, typeof(ToolBar)) };
		var boxes = new Control[] { new TextBox(), new PasswordBox(), new ComboBox(), new CheckBox(), inBar };
		var panel = new StackPanel { Resources = theme };
		foreach (var box in boxes.Take(4))
			panel.Children.Add(box);
		panel.Children.Add(bar);
		panel.Measure(new Size(400, 400));
		panel.Arrange(new Rect(0, 0, 400, 400));
		panel.UpdateLayout();

		foreach (var box in boxes) {
			Assert.Same(theme["InputBorder"], box.BorderBrush);
			Assert.Equal(new Thickness(1), box.BorderThickness);
			Assert.True(box.ActualHeight > 0, box.GetType().Name + " is not shown.");
			foreach (var background in new[] { "WindowBackground", "ToolWindowBackground", "ControlBackground" })
				Assert.True(Contrast(box.BorderBrush, (System.Windows.Media.Brush)theme[background]) >= 3, box.GetType().Name + " on " + background);
			Assert.True(Contrast(box.BorderBrush, box.Background) >= 3, box.GetType().Name + " on its own background");
		}
		Assert.InRange(inBar.ActualHeight, 18, 26);
	}

	[UIFact]
	public void TreeViewItem_Child()
	{
		ResourceDictionary theme = Load(ChildTheme());
		var item = new TreeViewItem { Header = "Parent", Items = { "Child" }, Resources = theme, Style = StyleFor(theme, typeof(TreeViewItem)) };
		Assert.True(item.ApplyTemplate());
		var expander = Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(item.Template.FindName("Expander", item));
		Assert.True(expander.ApplyTemplate());
		var arrow = Assert.IsType<System.Windows.Shapes.Path>(expander.Template.FindName("ExpandPath", expander));

		foreach (var (expanded, key) in new[] { (false, "TreeArrow"), (true, "TreeArrowExpanded") }) {
			expander.IsChecked = expanded;
			Assert.Equal(ColorOf(theme[key + "Fill"]), ColorOf(arrow.Fill));
			Assert.Equal(ColorOf(theme[key + "Stroke"]), ColorOf(arrow.Stroke));
		}

		static System.Windows.Media.Color ColorOf(object brush) => Assert.IsType<System.Windows.Media.SolidColorBrush>(brush).Color;
	}

	[UIFact]
	public void LinksAndGridHeaders_Child()
	{
		string name = ChildTheme();
		ResourceDictionary theme = Load(name);
		// A plain editor, as the Output pad has it.
		var editor = new ICSharpCode.AvalonEdit.TextEditor { Text = "http://example.com" };
		var host = new Border { Child = editor };
		host.Resources.MergedDictionaries.Add(theme);
		host.Measure(new Size(300, 100));
		host.Arrange(new Rect(0, 0, 300, 100));
		Assert.Same(theme["EditorHyperlinkForeground"], editor.TextArea.TextView.LinkTextForegroundBrush);

		if (name != "Dark")
			return; // the light theme keeps the framework's header
		var header = new System.Windows.Controls.Primitives.DataGridColumnHeader { Content = "Active" };
		header.Resources.MergedDictionaries.Add(theme);
		header.Style = StyleFor(theme, typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
		Assert.True(header.ApplyTemplate());
		Assert.Same(theme["ToolWindowBackground"], Assert.IsType<Border>(header.Template.FindName("HeaderBorder", header)).Background);
		Assert.IsType<System.Windows.Controls.Primitives.Thumb>(header.Template.FindName("PART_RightHeaderGripper", header));
	}

	[UIFact]
	public void TextBoxMenu_Child()
	{
		var dictionary = ICSharpCode.SharpDevelop.Workbench.TextBoxMenuStyles.AddTo(Load(ChildTheme()));
		foreach (string name in new[] { "EditorContextMenu", "EditorMenuItem", "ReconversionMenuItem" })
			Assert.NotNull(typeof(TextBox).Assembly.GetType("System.Windows.Documents.TextEditorContextMenu+" + name));

		var menu = (ContextMenu)Create("EditorContextMenu");
		var item = (MenuItem)Create("EditorMenuItem");
		menu.Resources.MergedDictionaries.Add(dictionary);
		menu.Items.Add(item);
		menu.ApplyTemplate();
		item.ApplyTemplate();

		Assert.Same(dictionary[typeof(ContextMenu)], menu.Style);
		Assert.Same(dictionary[typeof(MenuItem)], item.Style);
		Assert.Equal(dictionary["PopupBackground"].ToString(), menu.Background.ToString());
		Assert.Equal(dictionary["Foreground"].ToString(), menu.Foreground.ToString());

		static object Create(string name) => Activator.CreateInstance(typeof(TextBox).Assembly.GetType("System.Windows.Documents.TextEditorContextMenu+" + name)!, true)!;
	}

	/// <summary>Every page of the wizard and the dialog load and are drawn with the colours of the theme. For a look at them: a folder named by OD_TEST_PICTURES.</summary>
	[UIFact]
	public void IosSigningWindows_Child()
	{
		string theme = ChildTheme();
		var dictionary = Load(theme);
		string language = Environment.GetEnvironmentVariable("OD_TEST_LANGUAGE") is { Length: > 0 } culture ? "." + culture : "";
		foreach (var text in XDocument.Load(TranslatedFiles.OfTheIde($"StringResources{language}.resx")).Root!.Elements("data"))
			AddInTestSupport.KeyEchoingResourceService.Overrides[text.Attribute("name")!.Value] = text.Element("value")!.Value;
		foreach (string addIn in new[] { "Debugger/Debugger.AddIn", "Misc/Publishing" })
			foreach (var (key, value) in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(TranslatedFiles.OfAddIn("src/AddIns/" + addIn, language.TrimStart('.'))))!)
				AddInTestSupport.KeyEchoingResourceService.Overrides[key] = value;
		AddInTestSupport.InitializeServices();
		var device = new Debugger.AddIn.Ios.IosDevice("00008132-0000000000000001", "iPad", "27.0", true);
		var wizardWindow = Create(typeof(Debugger.AddIn.Ios.Signing.AddSigningTeamWindow));
		var wizard = (Wizard)wizardWindow.Content;
		foreach (WizardPage page in wizard.Items.Cast<WizardPage>().ToArray()) {
			// It would ask Apple when it is shown
			if (page.Name == "checkPage")
				continue;
			wizard.CurrentPage = page;
			Lay(wizard, new Size(600, 440));
			Assert.Equal(dictionary[SystemColors.ControlBrushKey].ToString(), page.Background.ToString());
			Assert.Equal(dictionary[SystemColors.WindowBrushKey].ToString(), page.HeaderBackground.ToString());
			Assert.Equal(page.Name != "createPage", WizardCommands.PreviousPage.CanExecute(null, wizard));
			Picture(wizard, theme + "-" + page.Name);
		}
		var xcodeWizard = (Wizard)Create(typeof(Debugger.AddIn.Ios.Signing.SignInXcodeWindow)).Content;
		foreach (WizardPage page in xcodeWizard.Items.Cast<WizardPage>().ToArray()) {
			xcodeWizard.CurrentPage = page;
			Lay(xcodeWizard, new Size(600, 400));
			Assert.False(WizardCommands.Finish.CanExecute(null, xcodeWizard), "Finish waits until Xcode has a new team");
			Assert.Equal(page.Name != "openPage", WizardCommands.PreviousPage.CanExecute(null, xcodeWizard));
			Picture(xcodeWizard, theme + "-xcode-" + page.Name);
		}
		var macWizard = (Wizard)Create(typeof(Debugger.AddIn.Ios.Signing.MacNotarizationWindow)).Content;
		// The last page would sign an application when it is shown
		foreach (WizardPage page in macWizard.Items.Cast<WizardPage>().Where(page => page.Name != "runPage").ToArray()) {
			macWizard.CurrentPage = page;
			Lay(macWizard, new Size(620, 500));
			Assert.False(WizardCommands.NextPage.CanExecute(null, macWizard));
			Picture(macWizard, theme + "-mac-" + page.Name);
		}
		var macSteps = new ICSharpCode.SharpDevelop.Gui.StepList();
		macSteps.Resources.MergedDictionaries.Add(dictionary);
		macSteps.Reset(new[] { "Sign", "Image", "Upload" });
		macSteps.Begin("Sign");
		macSteps.Begin("Image");
		macSteps.Report("60 / 87  libexample.dylib", 59, 87);
		Assert.Equal(new[] { "Done", "Running", "Waiting" }, macSteps.Steps.Select(step => step.State.ToString()));
		Assert.Equal("60 / 87  libexample.dylib", macSteps.Steps[1].Detail);
		Lay(macSteps, new Size(560, 160));
		Picture(macSteps, theme + "-steps");
		macSteps.End(false);
		Assert.Equal("Running", macSteps.Steps[1].State.ToString());
		var publishWizard = (Wizard)Create(typeof(ICSharpCode.Publishing.PublishWindow), null!, new ICSharpCode.SharpDevelop.Project.Publishing.PublishFormat[] { new SampleFormat("macOS", null), new SampleFormat("Windows", "Only on Windows.") }).Content;
		foreach (WizardPage page in publishWizard.Items.Cast<WizardPage>().ToArray()) {
			publishWizard.CurrentPage = page;
			Lay(publishWizard, new Size(620, 520));
			Picture(publishWizard, theme + "-publish-" + page.Name);
		}
		foreach (bool isAndroid in new[] { true, false }) {
			var keyDialog = (FrameworkElement)Create(typeof(ICSharpCode.Publishing.Signing.SigningKeyWindow), isAndroid).Content;
			Lay(keyDialog, new Size(504, isAndroid ? 500 : 200));
			Picture(keyDialog, theme + "-key-" + (isAndroid ? "android" : "windows"));
		}
		var dialog = (FrameworkElement)Create(typeof(Debugger.AddIn.Ios.Signing.SignForDeviceWindow), "MyApp", "com.companyname.MyApp", device).Content;
		Lay(dialog, new Size(520, 360));
		Picture(dialog, theme + "-dialog");
		var options = (FrameworkElement)XamlReader.Parse((string)typeof(Debugger.AddIn.Options.IosSigningOptionsPage).GetField("Xaml", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetRawConstantValue()!);
		options.Resources.MergedDictionaries.Add(dictionary);
		var team = new Debugger.AddIn.Ios.Signing.IosSigningTeam("TEAM000001", "Example", false);
		var model = (Debugger.AddIn.Options.IosSigningOptionsModel)Activator.CreateInstance(typeof(Debugger.AddIn.Options.IosSigningOptionsModel), true)!;
		foreach (var row in new[] { team, new Debugger.AddIn.Ios.Signing.IosSigningTeam("TEAM000002", "A Person", true) })
			model.Teams.Add((Debugger.AddIn.Options.IosSigningTeamRow)Activator.CreateInstance(typeof(Debugger.AddIn.Options.IosSigningTeamRow), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new object[] { row, row == team, row == team ? "com.example" : "me.person" }, null)!);
		model.Profiles.Add(new Debugger.AddIn.Options.IosSigningProfileRow("com.example.app", "Example"));
		options.DataContext = model;
		Lay(options, new Size(560, 480));
		Picture(options, theme + "-options");
		var prefix = (TextBox)options.FindName("IosSigningPrefix");
		Assert.Equal("com.example", prefix.Text);
		// As the radio buttons do it: the old one goes off, the new one on
		model.Teams[0].IsDefault = false;
		model.Teams[1].IsDefault = true;
		Assert.Equal("me.person", prefix.Text);
		model.Teams[1].IsDefault = false;
		model.Teams[0].IsDefault = true;
		Assert.Equal("com.example", prefix.Text);

		Window Create(Type type, params object[] arguments)
		{
			var window = (Window)Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, arguments, null)!;
			window.Resources.MergedDictionaries.Add(dictionary);
			return window;
		}

		static void Lay(FrameworkElement element, Size size)
		{
			element.Measure(size);
			element.Arrange(new Rect(size));
			element.UpdateLayout();
		}

		static void Picture(FrameworkElement element, string name)
		{
			if (Environment.GetEnvironmentVariable("OD_TEST_PICTURES") is not { Length: > 0 } folder)
				return;
			var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)element.ActualWidth * 2, (int)element.ActualHeight * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
			var background = new System.Windows.Media.DrawingVisual();
			using (var context = background.RenderOpen())
				context.DrawRectangle((System.Windows.Media.Brush)element.FindResource(SystemColors.WindowBrushKey), null, new Rect(element.RenderSize));
			bitmap.Render(background);
			bitmap.Render(element);
			var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
			using var stream = File.Create(Path.Combine(folder, name + ".png"));
			encoder.Save(stream);
		}
	}

	static string ChildTheme()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by ThemeControlTemplateTests in a fresh process.");
		string? theme = Environment.GetEnvironmentVariable("LIBREWPF_THEME");
		Assert.False(string.IsNullOrEmpty(theme), "The child process did not receive LIBREWPF_THEME.");
		return theme!;
	}

	static string ThemePath(string theme) =>
		Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Themes", $"Theme.{theme}.xaml");

	static ResourceDictionary Load(string theme)
	{
		using var stream = File.OpenRead(ThemePath(theme));
		return (ResourceDictionary)XamlReader.Load(stream);
	}

	static Style StyleFor(ResourceDictionary themeDictionary, Type target)
	{
		Assert.True(themeDictionary.Contains(target), $"The theme has no implicit style for {target.Name}.");
		return Assert.IsType<Style>(themeDictionary[target]);
	}

	/// <summary>A format with every kind of field.</summary>
	sealed class SampleFormat(string title, string? problem) : ICSharpCode.SharpDevelop.Project.Publishing.PublishFormat
	{
		public override string Id => title;
		public override string Title => title;
		public override string? Problem => problem;
		public override bool CanCustomize => true;
		public override IReadOnlyList<ICSharpCode.SharpDevelop.Project.Publishing.PublishField> CreateFields() => new ICSharpCode.SharpDevelop.Project.Publishing.PublishField[] {
			new("Name", "${res:Publishing.Field.Title}") { Property = "ApplicationTitle", Value = "My App" },
			new("Id", "${res:Publishing.Field.Id}") { Property = "ApplicationId", Value = "App", Check = _ => "${res:Publishing.Error.BadId}" },
			new("Zip", "${res:Debugger.MacSigning.Result.Zip}", ICSharpCode.SharpDevelop.Project.Publishing.PublishFieldKind.Flag),
			ICSharpCode.SharpDevelop.Project.Publishing.PublishFields.CreateRuntime("linux"),
			new("Key", "${res:Publishing.Android.KeyStore}", ICSharpCode.SharpDevelop.Project.Publishing.PublishFieldKind.File) { Hint = "${res:Publishing.Android.OptionsHint}" },
			new("Password", "${res:Publishing.Android.StorePassword}", ICSharpCode.SharpDevelop.Project.Publishing.PublishFieldKind.Secret),
			new("Hidden", "Hidden") { IsUsed = _ => false, Check = _ => "Hidden" },
		};
		public override Task<IReadOnlyList<string>> PublishAsync(ICSharpCode.SharpDevelop.Project.Publishing.PublishRun run, CancellationToken cancellationToken) => throw new NotSupportedException();
	}
}
