using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Condition = ICSharpCode.Core.Condition;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility.Build;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Walkthroughs pad, and the walkthroughs the IDE and its add-ins bring.</summary>
public sealed class WalkthroughViewTests
{
	[Fact]
	public void The_next_step_opens_when_the_condition_of_the_shown_one_was_true()
		=> WpfTestChild.Run("-method", "*WalkthroughViewChildTests.The_next_step_opens_when_the_condition_of_the_shown_one_was_true");

	/// <summary>The walkthroughs in the manifest the build makes of the IDE's own assembly.</summary>
	internal static XElement ShellWalkthroughs()
		=> AddInManifestGenerator.Generate(typeof(WalkthroughService).Assembly).Root!.Elements("Path").Single(p => (string?)p.Attribute("name") == WalkthroughService.Path);

	internal static Dictionary<string, string> Texts(string file)
	{
		IEnumerable<KeyValuePair<string, string>> texts = file.EndsWith(".json", StringComparison.Ordinal)
			? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!
			: XDocument.Load(file).Root!.Elements("data").Select(d => KeyValuePair.Create((string)d.Attribute("name")!, (string)d.Element("value")!));
		return texts.Where(text => text.Key.StartsWith("Walkthrough.", StringComparison.Ordinal)).ToDictionary();
	}

	internal static string Resources => Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "resources");

	/// <summary>The texts of the IDE's walkthroughs are in its own resources, those of an add-in in the add-in.</summary>
	[Theory]
	[InlineData("data/resources/StringResources.resx", "src/Main/Base/Project/Extensibility/ShellWalkthroughs.cs", "src/Main/Base/Project/Extensibility/WalkthroughService.cs",
		"src/Main/Extensibility/OpenDevelop.Extensibility/Walkthroughs.cs", "src/Main/Base/Project/Workbench/Walkthroughs")]
	[InlineData("src/AddIns/VersionControl/GitAddIn/.vsextension/string-resources.json", "src/AddIns/VersionControl/GitAddIn/Src/GitWalkthrough.cs")]
	[InlineData("src/AddIns/VersionControl/GitHubAddIn/.vsextension/string-resources.json", "src/AddIns/VersionControl/GitHubAddIn/Src/GitHubWalkthrough.cs")]
	[InlineData("src/AddIns/Debugger/Debugger.AddIn/.vsextension/string-resources.json", "src/AddIns/Debugger/Debugger.AddIn/DebuggingWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/DeviceManager/.vsextension/string-resources.json", "src/AddIns/Misc/DeviceManager/Src/MobileWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/Publishing/.vsextension/string-resources.json", "src/AddIns/Misc/Publishing/Src/PublishWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/Chat/Project/.vsextension/string-resources.json", "src/AddIns/Misc/Chat/Project/ChatWalkthrough.cs")]
	[InlineData("src/AddIns/Analysis/UnitTesting/.vsextension/string-resources.json", "src/AddIns/Analysis/UnitTesting/UnitTestingWalkthrough.cs")]
	[InlineData("src/AddIns/BackendBindings/CSharpBinding/Project/.vsextension/string-resources.json", "src/AddIns/BackendBindings/CSharpBinding/Project/Src/CSharpWalkthroughs.cs")]
	[InlineData("src/AddIns/BackendBindings/FSharpBinding/.vsextension/string-resources.json", "src/AddIns/BackendBindings/FSharpBinding/FSharpWalkthrough.cs")]
	[InlineData("src/AddIns/BackendBindings/TypeScriptBinding/.vsextension/string-resources.json", "src/AddIns/BackendBindings/TypeScriptBinding/NodeWalkthrough.cs")]
	[InlineData("src/AddIns/DisplayBindings/AssemblyProjects/.vsextension/string-resources.json", "src/AddIns/DisplayBindings/AssemblyProjects/AssemblyProjectsWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/PackageManagement/Project/.vsextension/string-resources.json", "src/AddIns/Misc/PackageManagement/Project/Src/PackageManagementWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/Terminal/Project/.vsextension/string-resources.json", "src/AddIns/Misc/Terminal/Project/Src/TerminalWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/TextTemplating/Project/.vsextension/string-resources.json", "src/AddIns/Misc/TextTemplating/Project/Src/TextTemplatingWalkthrough.cs")]
	[InlineData("src/AddIns/Misc/Translations/Project/.vsextension/string-resources.json", "src/AddIns/Misc/Translations/Project/Src/TranslationsWalkthrough.cs")]
	public void Every_text_of_the_walkthroughs_is_there_in_every_language(string resources, params string[] sources)
	{
		string root = ProductCopyrightTests.RepositoryRoot(), neutral = Path.Combine(root, resources), translated = TranslatedFiles.Folder(Path.GetDirectoryName(resources)!);
		Dictionary<string, string> english = Texts(neutral);
		string[] used = sources.Select(source => Path.Combine(root, source)).SelectMany(source => Directory.Exists(source) ? Directory.GetFiles(source) : [source])
			.SelectMany(file => Regex.Matches(File.ReadAllText(file), @"(?:\$\{res:|Localize |%)(Walkthrough\.[\w.]+)").Select(m => m.Groups[1].Value)).Distinct().Order().ToArray();
		// An add-in's walkthrough can use a text of the IDE's own, such as "Run the program".
		if (neutral.EndsWith(".json", StringComparison.Ordinal))
			used = used.Except(Texts(Path.Combine(Resources, "StringResources.resx")).Keys).ToArray();
		Assert.Equal(english.Keys.Order(), used);
		string[] translations = neutral.EndsWith(".resx", StringComparison.Ordinal) ? TranslatedFiles.OfTheIde()
			: Directory.GetFiles(translated, Path.GetFileName(neutral), SearchOption.AllDirectories);
		Assert.Equal(21, translations.Length);
		foreach (string file in translations) {
			Dictionary<string, string> texts = Texts(file);
			Assert.True(english.Keys.ToHashSet().SetEquals(texts.Keys), file + " lacks texts of the walkthroughs, or has some that nothing shows.");
			foreach (var (key, text) in texts) {
				Assert.False(string.IsNullOrWhiteSpace(text), file + ": " + key);
				// The lines of code are the same in every language, but for the texts in quotation marks.
				static string[] Code(string value) => value.Split('\n').Where(line => line.TrimEnd().EndsWith(';') || line.StartsWith("for ", StringComparison.Ordinal)).Select(line => Regex.Replace(line.Trim(), "\"[^\"]*\"", "\"\"")).ToArray();
				Assert.Equal(Code(english[key]), Code(text));
			}
		}
	}
}

[Collection(ProcessWideStateCollection.Name)]
public sealed class WalkthroughViewChildTests
{
	[UIFact]
	public void The_next_step_opens_when_the_condition_of_the_shown_one_was_true()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by WalkthroughViewTests in a fresh process.");
		SD.InitializeForUnitTests();
		var tree = (AddInTreeImpl)SD.GetRequiredService<IAddInTree>();
		var facts = new Facts();
		foreach (string name in new[] { "SolutionOpen", "ExtensionClientContext", "ExtensionCommandState" })
			Assert.True(tree.ConditionEvaluators.TryAdd(name, facts));
		// The real walkthroughs with the texts of a language, for a look at them.
		string culture = Environment.GetEnvironmentVariable("OD_TEST_LANGUAGE") is { Length: > 0 } language ? language + "." : "";
		Dictionary<string, string> texts = WalkthroughViewTests.Texts(TranslatedFiles.OfTheIde("StringResources." + culture + "resx"));
		XElement path = WalkthroughViewTests.ShellWalkthroughs();
		var container = (System.ComponentModel.Design.IServiceContainer)SD.GetRequiredService<System.ComponentModel.Design.IServiceContainer>();
		var strings = new ResourceServiceImpl(AppContext.BaseDirectory, SD.PropertyService);
		strings.RegisterNeutralStrings(new Strings(texts));
		container.AddService(typeof(IResourceService), strings);
		var manifest = new XElement("AddIn", new XAttribute("name", "Test"), new XElement("Manifest", new XElement("Identity", new XAttribute("name", "Test"), new XAttribute("version", "1.0"))), path);
		AddIn addIn = AddIn.Load(tree, new StringReader(manifest.ToString()));
		addIn.Enabled = true;
		tree.InsertAddIn(addIn);
		var service = new WalkthroughService(() => tree.GetTreeNode(WalkthroughService.Path).Codons, codon => tree.GetTreeNode(WalkthroughService.Path + "/" + codon.Id).Codons, new Properties());

		var view = new WalkthroughView(service);
		string theme = Environment.GetEnvironmentVariable("OD_TEST_THEME") is { Length: > 0 } wanted ? wanted : "Light";
		view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme." + theme + ".xaml", UriKind.Relative) });
		// Without a window, so that nothing appears on the screen; Loaded needs a source.
		var source = new NoWindow { RootVisual = view };
		void Layout()
		{
			for (int pass = 0; pass < 5; pass++) {
				view.Measure(new Size(330, 620));
				view.Arrange(new Rect(0, 0, 330, 620));
				view.UpdateLayout();
				Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
			}
		}
		try {
			Layout();
			Assert.Null(view.ShownId);
			Picture(view, "list");
			// A click on a heading closes its group, and it stays closed when the list is made anew.
			ToggleButton[] Headers() => All<ToggleButton>((DependencyObject)view.FindName("cards")).ToArray();
			int Cards() => All<Button>((DependencyObject)view.FindName("cards")).Count(card => card.IsVisible);
			Assert.Equal(service.Groups.Select(group => group.Title + " 0/" + group.Walkthroughs.Count), Headers().Select(System.Windows.Automation.AutomationProperties.GetName));
			Assert.Equal(service.Walkthroughs.Count, Cards());
			void Click(ToggleButton header) => ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(header)).Toggle();
			Click(Headers()[0]);
			view.ShowList();
			Layout();
			Assert.Equal(service.Walkthroughs.Count - service.Groups[0].Walkthroughs.Count, Cards());
			Assert.False(Headers()[0].IsChecked);
			Picture(view, "closed");
			Click(Headers()[0]);
			Layout();
			Assert.Equal(service.Walkthroughs.Count, Cards());
			WalkthroughItem learn = service.Walkthroughs.Single(w => w.Id.EndsWith(".learn-csharp", StringComparison.Ordinal));
			view.Show(learn);
			Layout();
			Assert.Equal(learn.Id, view.ShownId);
			Assert.Equal([learn.Steps[0].Text], Open(view, learn));
			Picture(view, "steps");

			// Another language of the IDE: the open walkthrough shows it, and the open step stays open.
			foreach (string key in texts.Keys.ToArray())
				texts[key] = "~" + texts[key];
			strings.Language = "de";
			Layout();
			Assert.StartsWith("~", learn.Title);
			Assert.Equal(learn.Title, ((TextBlock)view.FindName("titleText")).Text);
			Assert.Equal(learn.Description, ((TextBlock)view.FindName("descriptionText")).Text);
			Assert.Equal([learn.Steps[0].Text], Open(view, learn));

			facts.Values["Solution.ProjectCapabilities"] = "CSharp";
			service.Refresh();
			Layout();
			Assert.True(learn.Steps[0].IsDone);
			Assert.Equal([learn.Steps[1].Text], Open(view, learn));

			// The circle is the user's own mark.
			CheckBox[] circles = All<CheckBox>((DependencyObject)view.FindName("steps")).ToArray();
			Assert.Equal(learn.Steps.Count, circles.Length);
			Assert.Equal([true, false], circles.Take(2).Select(c => c.IsChecked == true));
			facts.Values["Shell.ActiveEditorFileName"] = "Program.cs";
			facts.Values["OpenDevelop.ActiveDocumentState"] = "dirty";
			service.Refresh();
			Layout();
			// The lines to write stay in sight while the user writes them.
			Assert.True(learn.Steps[1].IsDone);
			Assert.Equal([learn.Steps[1].Text, learn.Steps[2].Text], Open(view, learn));
			facts.Values.Clear();
			circles[1].IsChecked = false;
			Layout();
			view.Show(learn);
			Layout();
			Assert.Equal([learn.Steps[1].Text], Open(view, learn));
			circles = All<CheckBox>((DependencyObject)view.FindName("steps")).ToArray();
			circles[1].IsChecked = true;
			Layout();
			Assert.True(learn.Steps[1].IsDone);
			Assert.Equal([learn.Steps[2].Text], Open(view, learn));
			Picture(view, "progress");

			// Finished: only the last step is open, whose button completed it.
			foreach (WalkthroughStepItem step in learn.Steps)
				step.IsDone = true;
			Layout();
			Assert.True(learn.Steps[^1].IsCompletedByAction);
			Assert.Equal([learn.Steps[^1].Text], Open(view, learn));

			// The button opens a window and completes the step: its text stays in sight for the work in that window.
			WalkthroughItem ide = service.Walkthroughs.Single(w => w.Id.EndsWith(".know-the-ide", StringComparison.Ordinal));
			int options = ide.Steps.ToList().FindIndex(step => step.Id.EndsWith("options", StringComparison.Ordinal));
			Assert.True(ide.Steps[options].IsCompletedByAction);
			foreach (WalkthroughStepItem step in ide.Steps.Take(options))
				step.IsDone = true;
			view.Show(ide);
			Layout();
			Assert.Equal([ide.Steps[options].Text], Open(view, ide));
			ide.Steps[options].IsDone = true;
			Layout();
			Assert.Equal([ide.Steps[options].Text, ide.Steps[options + 1].Text], Open(view, ide));
			// The user's own mark closes it.
			ide.Steps[options].IsDone = false;
			view.Show(ide);
			Layout();
			All<CheckBox>((DependencyObject)view.FindName("steps")).ElementAt(options).IsChecked = true;
			Layout();
			Assert.Equal([ide.Steps[options + 1].Text], Open(view, ide));
			view.ShowList();
			Assert.Null(view.ShownId);
		} finally {
			source.RootVisual = null;
			SD.TearDownForUnitTests();
		}
	}

	static string[] Open(WalkthroughView view, WalkthroughItem walkthrough)
	{
		string[] visible = All<TextBox>((DependencyObject)view.FindName("steps")).Select(t => t.Text).ToArray();
		return walkthrough.Steps.Select(s => s.Text).Where(visible.Contains).ToArray();
	}

	internal static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			if (child is UIElement { Visibility: not Visibility.Visible })
				continue;
			if (child is T found)
				yield return found;
			foreach (T deeper in All<T>(child))
				yield return deeper;
		}
	}

	/// <summary>For a look at it: files in the folder named by OD_TEST_PICTURE.</summary>
	internal static void Picture(FrameworkElement element, string name)
	{
		if (Environment.GetEnvironmentVariable("OD_TEST_PICTURE") is not { Length: > 0 } folder)
			return;
		var bitmap = new RenderTargetBitmap((int)element.ActualWidth * 2, (int)element.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
		bitmap.Render(element);
		var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
		using var stream = File.Create(Path.Combine(folder, name + ".png"));
		encoder.Save(stream);
	}

	internal sealed class NoWindow : PresentationSource
	{
		Visual? root;

		public NoWindow() => AddSource();

		public override Visual? RootVisual {
			get => root;
			set {
				Visual? old = root;
				root = value;
				RootChanged(old, value);
			}
		}

		public override bool IsDisposed => false;

		protected override CompositionTarget? GetCompositionTargetCore() => null;
	}

	internal sealed class Strings(Dictionary<string, string> texts) : System.Resources.ResourceManager
	{
		public override string? GetString(string name) => texts.GetValueOrDefault(name);
		public override string? GetString(string name, System.Globalization.CultureInfo? culture) => texts.GetValueOrDefault(name);
	}

	internal sealed class Facts : IConditionEvaluator
	{
		public readonly Dictionary<string, string> Values = [];

		public bool IsValid(object parameter, Condition condition) => condition.Name == "ExtensionClientContext"
			&& Regex.IsMatch(Values.GetValueOrDefault(condition.Properties["key"], ""), condition.Properties["pattern"]);
	}
}
