using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Start Page fills its width, whatever that is: cards and recent solutions leave no empty part beside them.</summary>
public sealed class StartPageLayoutTests
{
	[Fact]
	public void The_page_fills_every_width()
		=> WpfTestChild.Run("-method", "*StartPageLayoutChildTests.The_page_fills_every_width");
}

[Collection(ProcessWideStateCollection.Name)]
public sealed class StartPageLayoutChildTests
{
	public sealed record Row(string Name, string LastModification, string Path);

	public sealed record Data(string Version, string Copyright, Row[] Recent, bool HasRecent, string? Logo = null);

	[UIFact]
	public void The_page_fills_every_width()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by StartPageLayoutTests in a fresh process.");
		SD.InitializeForUnitTests();
		var tree = (AddInTreeImpl)SD.GetRequiredService<IAddInTree>();
		foreach (string name in new[] { "SolutionOpen", "ExtensionClientContext", "ExtensionCommandState" })
			tree.ConditionEvaluators.TryAdd(name, new WalkthroughViewChildTests.Facts());
		string root = ProductCopyrightTests.RepositoryRoot(), project = Path.Combine(root, "src", "AddIns", "Misc", "StartPage", "Project");
		Dictionary<string, string> texts = XDocument.Load(Path.Combine(WalkthroughViewTests.Resources, "StringResources.resx")).Root!.Elements("data")
			.ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);
		foreach (var (key, text) in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(project, ".vsextension", "string-resources.json")))!)
			texts[key] = text;
		var container = (System.ComponentModel.Design.IServiceContainer)SD.GetRequiredService<System.ComponentModel.Design.IServiceContainer>();
		var strings = new ResourceServiceImpl(AppContext.BaseDirectory, SD.PropertyService);
		strings.RegisterNeutralStrings(new WalkthroughViewChildTests.Strings(texts));
		container.AddService(typeof(IResourceService), strings);
		AddIn addIn = AddIn.Load(tree, new StringReader(new XElement("AddIn", new XAttribute("name", "Test"),
			new XElement("Manifest", new XElement("Identity", new XAttribute("name", "Test"), new XAttribute("version", "1.0"))), WalkthroughViewTests.ShellWalkthroughs()).ToString()));
		addIn.Enabled = true;
		tree.InsertAddIn(addIn);

		// The page's text, as the extension sends it to the IDE.
		string source = File.ReadAllText(Path.Combine(project, "Src", "StartPageExtension.cs")), start = "const string Xaml = \"\"\"";
		int from = source.IndexOf(start, StringComparison.Ordinal) + start.Length;
		var page = (FrameworkElement)XamlReader.Parse(source[from..source.IndexOf("\"\"\"", from, StringComparison.Ordinal)]);
		page.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme." + (Environment.GetEnvironmentVariable("OD_TEST_THEME") ?? "Light") + ".xaml", UriKind.Relative) });
		page.DataContext = new Data("OpenDevelop 6.0.0", "2026", [
			new("Shop", "12/27/2026", "/Users/someone/Projects/Shop/Shop.slnx"),
			new("A.Solution.With.A.Long.Name", "11/2/2026", "/Users/someone/Projects/Customers/2026/Northwind/A.Solution.With.A.Long.Name/A.Solution.With.A.Long.Name.sln"),
		], true, new Uri(Path.Combine(project, "Resources", "opendevelop.png")).AbsoluteUri);
		// The theme styles only lists with columns by itself.
		Assert.Same(page.FindResource("WindowBackground"), ((ListView)page.FindName("RecentList")).Background);
		var window = new WalkthroughViewChildTests.NoWindow { RootVisual = page };
		try {
			foreach (int width in new[] { 320, 560, 800, 1100, 1700, 320 }) {
				for (int pass = 0; pass < 5; pass++) {
					page.Measure(new Size(width, 760));
					page.Arrange(new Rect(0, 0, width, 760));
					page.UpdateLayout();
					Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
				}
				WalkthroughViewChildTests.Picture(page, "startpage-" + width);
				Rect Bounds(FrameworkElement element) => element.TransformToAncestor(page).TransformBounds(new Rect(element.RenderSize));

				var section = WalkthroughViewChildTests.All<WalkthroughCards>(page).Single();
				Rect[] cards = WalkthroughViewChildTests.All<Button>(section).Where(b => b.Content is Border).Select(Bounds).ToArray();
				Assert.InRange(cards.Length, 2, 8);
				var rows = cards.GroupBy(c => Math.Round(c.Top)).ToArray();
				Assert.True(rows.Length == 1 || rows.All(row => row.Count() == 1), width + ": the last row of cards is not full");
				Assert.All(rows, row => Assert.InRange(row.Max(c => c.Right), Bounds(section).Right - 25, Bounds(section).Right - 5));
				Assert.All(cards, card => Assert.InRange(card.Width, 230, 520));

				// Beside the solutions in a wide window, below them in a narrow one.
				var list = WalkthroughViewChildTests.All<ListView>(page).Single();
				Rect listBounds = Bounds(list);
				Assert.Equal(width >= 900, Bounds(section).Left > listBounds.Right);
				Assert.Equal(width < 900, Bounds(section).Top > listBounds.Bottom);
				Assert.InRange(Bounds(section).Right, width - 20, width);
				foreach (TextBlock date in WalkthroughViewChildTests.All<TextBlock>(list).Where(t => t.Text.EndsWith("/2026", StringComparison.Ordinal)))
					Assert.InRange(Bounds(date).Right, listBounds.Right - 30, listBounds.Right);
				foreach (Button button in WalkthroughViewChildTests.All<Button>(page))
					Assert.InRange(Bounds(button).Right, 0, width);
			}
		} finally {
			window.RootVisual = null;
			SD.TearDownForUnitTests();
		}
	}
}
