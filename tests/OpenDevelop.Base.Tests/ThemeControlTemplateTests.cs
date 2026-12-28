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

	[Fact]
	public void ACheckedToggleButtonIsReadableInTheDarkTheme()
		=> WpfTestChild.Run("-method", "*ThemeControlTemplateChildTests.ToggleButton_Child", ("LIBREWPF_THEME", "Dark"));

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
		double text = Luminance(toggle.Foreground), fill = Luminance(border.Background);
		Assert.True((Math.Max(text, fill) + 0.05) / (Math.Min(text, fill) + 0.05) >= 4.5, "The contrast is too low.");

		// The relative luminance of WCAG.
		static double Luminance(System.Windows.Media.Brush brush)
		{
			var color = Assert.IsType<System.Windows.Media.SolidColorBrush>(brush).Color;
			static double Part(byte value) => value / 255.0 is var part && part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
			return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);
		}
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
}
