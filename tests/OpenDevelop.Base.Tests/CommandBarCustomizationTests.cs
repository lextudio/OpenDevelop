using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the user changes in the menus and tool bars of the main window: the file, and how it is applied to what the add-ins contribute.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class CommandBarCustomizationTests : IDisposable
{
	const string Bar = "/SharpDevelop/Workbench/ToolBar/Standard";
	static readonly string[] Defaults = ["A", "B", "C", "D", "E"];

	readonly string directory = Directory.CreateTempSubdirectory("od-command-bars").FullName;
	string FilePath => Path.Combine(directory, "CommandBars.xml");

	public void Dispose()
	{
		CommandBarCustomization.Use(null);
		Directory.Delete(directory, true);
	}

	static string Show(CommandBarsFile file, params string[] defaults)
		=> string.Join(" ", file.Arrange(Bar, defaults.Length == 0 ? Defaults : defaults, IsKnown, out _).Select(i => i.Id));

	static bool IsKnown(string command) => command != "class:Gone";

	static void Change(CommandBarsFile file, Action<List<CommandBarItem>> edit, params string[] defaults) => file.Change(Bar, defaults.Length == 0 ? Defaults : defaults, IsKnown, edit);

	static void Remove(List<CommandBarItem> items, string id) => items.RemoveAll(i => i.Id == id);

	static void Move(List<CommandBarItem> items, string id, int index)
	{
		var item = items.Single(i => i.Id == id);
		items.Remove(item);
		items.Insert(index, item);
	}

	CommandBarsFile Reload(CommandBarsFile file)
	{
		file.Save(FilePath);
		return CommandBarsFile.Load(FilePath, message => Assert.Fail(message));
	}

	[Fact]
	public void ChangesComeBackAndOnlyDifferencesAreWritten()
	{
		var file = new CommandBarsFile();
		Change(file, items => {
			Move(items, "E", 0);
			Move(items, "B", 4);
			Remove(items, "C");
			items.Insert(2, new CommandBarItem { Id = file.NewUserId(), Command = "class:New" });
		});
		Change(file, items => items.Add(new CommandBarItem { Id = file.NewUserId(), IsSeparator = true }));

		file = Reload(file);
		Assert.Equal("E A user:1 D B user:2", Show(file));
		file.Arrange(Bar, Defaults, IsKnown, out var removed);
		Assert.Equal("C", Assert.Single(removed).Id);
		var entries = XDocument.Load(FilePath).Root.Element("Bar").Elements().Select(e => (string)e.Attribute("id"));
		Assert.DoesNotContain("A", entries);
	}

	[Fact]
	public void EveryOrderCanBeWritten()
	{
		var random = new Random(1);
		for (int round = 0; round < 200; round++) {
			var file = new CommandBarsFile();
			string[] wanted = [];
			for (int step = 0; step < 3; step++) {
				Change(file, items => {
					var shuffled = items.OrderBy(_ => random.Next()).Take(random.Next(1, 6)).ToList();
					shuffled.Insert(random.Next(shuffled.Count + 1), new CommandBarItem { Id = file.NewUserId(), Command = "class:New" });
					items.Clear();
					items.AddRange(shuffled);
					wanted = shuffled.Select(i => i.Id).ToArray();
				});
				Assert.Equal(string.Join(" ", wanted), Show(file));
			}
		}
	}

	[Fact]
	public void AnItemAnAddInBringsLaterIsAtItsOwnPlace()
	{
		var file = new CommandBarsFile();
		Change(file, items => { Remove(items, "B"); Move(items, "E", 0); });
		Assert.Equal("E A New C D", Show(file, "A", "B", "New", "C", "D", "E"));
	}

	[Fact]
	public void WhatIsNotThereWaitsInTheFile()
	{
		var file = new CommandBarsFile();
		Change(file, items => { Remove(items, "B"); Move(items, "E", 0); });
		// An added command and two items whose add-in is disabled now, and another change meanwhile.
		file = Reload(file);
		Assert.Equal("A C D", Show(file, "A", "C", "D"));
		Change(file, items => Move(items, "D", 0), "A", "C", "D");
		Assert.Equal("D A C", Show(file, "A", "C", "D"));
		string all = Show(file);
		Assert.DoesNotContain("B", all);
		Assert.StartsWith("E", all);

		var gone = XElement.Parse($"<CommandBars version='1'><Bar path='{Bar}'><Add id='user:1' command='class:Gone' after='A'/><Add id='user:2' command='class:New' after='user:1' before='C'/><Add id='user:3' command='class:New' after='gone'/></Bar><Future/></CommandBars>");
		gone.Save(FilePath);
		file = CommandBarsFile.Load(FilePath);
		Assert.Equal("A B user:2 C D E user:3", Show(file));
		Change(file, items => Remove(items, "user:3"));
		file.Save(FilePath);
		string text = File.ReadAllText(FilePath);
		Assert.Contains("class:Gone", text);
		Assert.DoesNotContain("user:3", text);
		Assert.Contains("<Future", text);
	}

	[Fact]
	public void AnIdThatComesTwiceIsTwoItems()
	{
		var file = new CommandBarsFile();
		Change(file, items => Remove(items, "A#2"), "A", "B", "A");
		Assert.Equal("A B", Show(file, "A", "B", "A"));
	}

	[Fact]
	public void ResetForgetsABarWithItsMenus()
	{
		var file = new CommandBarsFile();
		foreach (string path in new[] { Bar, Bar + "/Sub", Bar + "2" })
			file.Change(path, Defaults, IsKnown, items => Remove(items, "A"));
		file.Reset(Bar);
		Assert.Equal("A B C D E", Show(file));
		Assert.Equal(5, file.Arrange(Bar + "/Sub", Defaults, IsKnown, out _).Count);
		Assert.Equal(4, file.Arrange(Bar + "2", Defaults, IsKnown, out _).Count);
		file.Strips = new XElement("Strips", new XElement("Strip", new XAttribute("id", "user:1")));
		file.ResetAll();
		Assert.False(file.HasBars);
		Assert.Null(file.Strips);
		// Putting everything back by hand leaves nothing in the file either.
		Change(file, items => Remove(items, "A"));
		Change(file, items => items.Insert(0, new CommandBarItem { Id = "A" }));
		Assert.False(file.HasBars);
	}

	[Theory]
	[InlineData("<CommandBars><Bar")]
	[InlineData("<Other/>")]
	[InlineData("")]
	public void ABrokenFileMeansTheDefaultsAndOneWarning(string content)
	{
		File.WriteAllText(FilePath, content);
		var problems = new List<string>();
		var file = CommandBarsFile.Load(FilePath, problems.Add);
		Assert.Equal("A B C D E", Show(file));
		Assert.Single(problems);
		file.Save(FilePath);
		Assert.Equal(content, File.ReadAllText(FilePath + ".corrupt"));
		Assert.Single(Directory.GetFiles(directory, "*.xml"));
		Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
	}

	[Fact]
	public void AnotherWindowsChangeStays()
	{
		CommandBarCustomization.Use(FilePath);
		Assert.False(CommandBarCustomization.Current.HasBars);
		var other = new CommandBarsFile();
		Change(other, items => Remove(items, "A"));
		other.Save(FilePath);
		CommandBarCustomization.Change(file => Change(file, items => Remove(items, "B")));
		Assert.Equal("C D E", Show(CommandBarCustomization.Current));
		Assert.Equal("C D E", Show(CommandBarsFile.Load(FilePath)));
	}

	[Fact]
	public void TheFileOf600IsReadUntilThereIsANewOne()
	{
		string older = Path.Combine(directory, "ToolBarLayout.xml");
		const string content = "<ToolBarLayout><Strip id=\"C\" /><Strip id=\"A\" /></ToolBarLayout>";
		File.WriteAllText(older, content);
		CommandBarCustomization.Use(FilePath, older);
		Assert.Equal(["C", "A"], CommandBarCustomization.Current.Strips.Elements("Strip").Select(e => (string)e.Attribute("id")));
		CommandBarCustomization.Change(file => file.ResetAll());
		CommandBarCustomization.Use(FilePath, older);
		Assert.Null(CommandBarCustomization.Current.Strips);
		Assert.Equal(content, File.ReadAllText(older));
	}

	const string Manifest = """
<AddIn name="BarTest">
  <Runtime><Import assembly=":PresentationFramework"/></Runtime>
  <Manifest><Identity name="BarTest" version="1.0"/></Manifest>
  <Path name="/SharpDevelop/Workbench/MainMenu">
    <MenuItem id="BarTestMenu" label="Test" type="Menu">
      <MenuItem id="One" label="&amp;One" link="https://example.com/1" shortcut="Control|Shift|F11"/>
      <MenuItem id="Two" label="&amp;Two" link="https://example.com/2"/>
      <MenuItem id="Sub" label="Sub" type="Menu"><MenuItem id="Three" label="T&amp;hree" link="https://example.com/3"/></MenuItem>
    </MenuItem>
  </Path>
  <Path name="/SharpDevelop/Workbench/ToolBar/BarTest">
    <ToolbarItem id="ButtonOne" tooltip="First" link="https://example.com/b" shortcut="Control|Shift|F12"/>
    <ToolbarItem id="Line" type="Separator"/>
    <ToolbarItem id="Box" type="Custom" class="System.Windows.Controls.TextBox"/>
  </Path>
  <Path name="/SharpDevelop/Pads/BarTest/ContextMenu">
    <MenuItem id="Four" label="&amp;Four" link="https://example.com/4"/>
    <MenuItem id="Five" label="F&amp;ive" link="https://example.com/5"/>
  </Path>
</AddIn>
""";

	const string TestContextMenu = "/SharpDevelop/Pads/BarTest/ContextMenu";
	const string TestMenu = "/SharpDevelop/Workbench/MainMenu/BarTestMenu", TestBar = CommandBarCustomization.ToolBarPath + "/BarTest";

	static void InsertTestAddIn()
	{
		var tree = (AddInTreeImpl)SD.GetRequiredService<IAddInTree>();
		AddIn addIn = AddIn.Load(tree, new StringReader(Manifest));
		addIn.Enabled = true;
		tree.InsertAddIn(addIn);
	}

	static string ShowRows(string path) => string.Join(" ", CommandBarCustomization.GetRows(path, null).Select(r => r.IsSeparator ? "-" : (r.Label ?? r.Item.Id) + (r.IsMenu ? ">" : "")));

	[Fact]
	public void ANameAndAStyleStayWithTheirItem()
	{
		var file = new CommandBarsFile();
		string added = file.NewUserId();
		Change(file, items => {
			items[1] = items[1] with { Name = "&Mine", Style = CommandBarItemStyle.ImageAndText };
			items.Add(new CommandBarItem { Id = added, Command = "class:New", Name = "Added" });
		});
		file = Reload(file);
		var arranged = file.Arrange(Bar, Defaults, IsKnown, out _);
		Assert.Equal(("&Mine", CommandBarItemStyle.ImageAndText), (arranged[1].Name, arranged[1].Style));
		Assert.Equal("Added", arranged[^1].Name);
		Assert.All(arranged.Where(i => i.Id != "B" && i.Id != added), i => Assert.Null(i.Name));

		// Another change keeps them, and one of an add-in that is removed has them when it comes back; one of the user is forgotten.
		Change(file, items => { Move(items, "B", 0); Remove(items, added); });
		Change(file, items => Remove(items, "B"));
		file.Arrange(Bar, Defaults, IsKnown, out var removed);
		Assert.Equal("&Mine", Assert.Single(removed).Name);
		Change(file, items => items.Insert(1, removed[0]));
		file = Reload(file);
		Assert.Equal("&Mine", file.Arrange(Bar, Defaults, IsKnown, out _)[1].Name);
		Assert.DoesNotContain("Added", File.ReadAllText(FilePath));

		Change(file, items => items[1] = items[1] with { Name = null, Style = default });
		Assert.False(file.HasBars);
	}

	[UIFact]
	public void ItemsShowTheNameAndTheStyleTheUserChose()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			CommandBarCustomization.Use(FilePath);
			var owner = new Border();
			var bar = ToolBarService.CreateToolBar(owner, null, TestBar);
			void Change(string path, string id, string name, CommandBarItemStyle style)
			{
				CommandBarCustomization.ChangeItems(path, null, (items, _) => {
					int index = items.FindIndex(i => i.Id == id);
					items[index] = items[index] with { Name = name, Style = style };
				});
				ToolBarService.RefreshToolBar(bar, owner, null, TestBar);
			}
			// This button has a tool tip only.
			Change(TestBar, "ButtonOne", null, CommandBarItemStyle.TextOnly);
			Assert.Equal("First", Assert.IsType<Label>(((Button)bar.Items[0]).Content).Content);
			Change(TestBar, "ButtonOne", "&Mine && yours", CommandBarItemStyle.ImageAndText);
			var button = (Button)bar.Items[0];
			Assert.Equal("Mine & yours", Assert.IsType<Label>(button.Content).Content);
			Assert.StartsWith("Mine & yours (", (string)button.ToolTip);
			Assert.Equal("Mine & yours - Box", ShowRows(TestBar));
			Assert.Equal("&Mine && yours", CommandBarCustomization.GetRows(TestBar, null)[0].EditableName);
			Assert.All(CommandBarCustomization.GetRows(TestBar, null).Skip(1), row => Assert.Null(row.EditableName));

			Change(TestMenu, "Two", "Se&cond", CommandBarItemStyle.Default);
			MenuItem Top()
			{
				var top = Assert.IsAssignableFrom<MenuItem>(Assert.Single(MenuService.CreateMenuItems(owner, null, "/SharpDevelop/Workbench/MainMenu", "Test", true)));
				MenuService.ExpandSubmenus(top);
				return top;
			}
			Assert.Equal("Se_cond", ((MenuItem)Top().Items[1]).Header);
			CommandBarCustomization.Change(file => file.ResetAll());
			Assert.Equal("_Two", ((MenuItem)Top().Items[1]).Header);
		} finally {
			SD.TearDownForUnitTests();
		}
	}

	[UIFact]
	public void AContextMenuFollowsTheChangesAlsoWhenItIsKept()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			CommandBarCustomization.Use(FilePath);
			object mainWindow = new();
			MenuService.CreateMenuItems(null, mainWindow, "/SharpDevelop/Workbench/MainMenu", "Test");
			var context = new object();
			var menu = MenuService.CreateContextMenu(context, TestContextMenu);
			string Open()
			{
				menu.RaiseEvent(new System.Windows.RoutedEventArgs(ContextMenu.OpenedEvent));
				return string.Join(" ", menu.Items.OfType<MenuItem>().Select(i => i.Header));
			}
			Assert.Equal("_Four F_ive", Open());
			CommandBarCustomization.ChangeItems(TestContextMenu, null, (items, id) => {
				Remove(items, "Four");
				items.Add(new CommandBarItem { Id = id, Command = "item:BarTest/Two" });
			});
			Assert.Equal("F_ive _Two", Open());
			// A command of the main window runs as it does there.
			Assert.Equal([context, mainWindow], menu.Items.OfType<MenuItem>().Select(i => i.CommandParameter));

			// The removed one can be added here again, but nowhere else.
			Assert.Contains(CommandBarCustomization.GetAddableCommands(SD.AddInTree.AddIns, TestContextMenu), c => c.Key == "item:BarTest/Four");
			Assert.DoesNotContain(CommandBarCustomization.GetAddableCommands(SD.AddInTree.AddIns, TestBar), c => c.Key == "item:BarTest/Four");
			Assert.Equal("item:BarTest/Four", CommandBarCustomization.GetRows(TestContextMenu, null, withRemoved: true).Single(r => r.IsRemoved).CommandKey);
			CommandBarCustomization.Change(file => file.ResetAll());
			Assert.Equal("_Four F_ive", Open());
		} finally {
			SD.TearDownForUnitTests();
		}
	}

	[UIFact]
	public void TheRowsOfTheDialogFollowTheChanges()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			CommandBarCustomization.Use(FilePath);
			Assert.Equal("One Two Sub>", ShowRows(TestMenu));
			Assert.Equal(TestMenu + "/Sub", CommandBarCustomization.GetRows(TestMenu, null)[2].Path);
			Assert.Equal("Three", ShowRows(TestMenu + "/Sub"));
			Assert.Equal("First - Box", ShowRows(TestBar));

			var ids = new List<string>();
			for (int i = 0; i < 2; i++) {
				CommandBarCustomization.ChangeItems(TestBar, null, (items, newId) => {
					ids.Add(newId);
					items.Insert(0, new CommandBarItem { Id = newId, Command = "item:BarTest/Two" });
				});
			}
			Assert.Equal(2, ids.Distinct().Count());
			CommandBarCustomization.ChangeItems(TestMenu, null, (items, _) => items.Clear());
			Assert.Equal("Two Two First - Box", ShowRows(TestBar));
			Assert.Equal("", ShowRows(TestMenu));
			Assert.True(CommandBarCustomization.Current.IsChanged(TestMenu));
			Assert.False(CommandBarCustomization.Current.IsChanged(TestMenu + "/Sub"));

			Assert.True(CommandBarCustomization.IsEmptied(TestBar, null));
			Assert.Equal(["Box", "ButtonOne", "One", "Three", "Two"], CommandBarCustomization.GetAddableCommands(SD.AddInTree.AddIns).SelectMany(c => c.Items).Select(c => c.Id).Append("Box").Order());
		} finally {
			SD.TearDownForUnitTests();
		}
	}

	[UIFact]
	public void ARemovedItemIsListedAtItsPlaceAndComesBackThere()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			CommandBarCustomization.Use(FilePath);
			CommandBarCustomization.ChangeItems(TestBar, null, (items, id) => items.Insert(1, new CommandBarItem { Id = id, Command = "item:BarTest/Two" }));
			CommandBarCustomization.ChangeItems(TestBar, null, (items, _) => { Remove(items, "ButtonOne"); Remove(items, "Box"); });
			Assert.Equal("Two -", ShowRows(TestBar));
			var rows = CommandBarCustomization.GetRows(TestBar, null, withRemoved: true);
			Assert.Equal(["ButtonOne", "Box"], rows.Where(r => r.IsRemoved).Select(r => r.Item.Id));
			Assert.Equal("First", rows[0].Label);
			Assert.Equal("Box", rows[^1].Item.Id);

			var order = rows.Select(r => r.Item.Id).ToList();
			CommandBarCustomization.ChangeItems(TestBar, null, (items, _) => Remove(items, order[1]));
			CommandBarCustomization.ChangeItems(TestBar, null, (items, _) => CommandBarCustomization.InsertInOrder(items, order, rows[^1].Item));
			CommandBarCustomization.ChangeItems(TestBar, null, (items, _) => CommandBarCustomization.InsertInOrder(items, order, rows[1].Item));
			CommandBarCustomization.ChangeItems(TestBar, null, (items, _) => CommandBarCustomization.InsertInOrder(items, order, rows[0].Item));
			Assert.Equal("First Two - Box", ShowRows(TestBar));
		} finally {
			SD.TearDownForUnitTests();
		}
	}

	[UIFact]
	public void AButtonClosesThePopupOfTheHiddenItems()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			CommandBarCustomization.Use(FilePath);
			var bar = ToolBarService.CreateToolBar(new Border(), null, TestBar);
			var button = Assert.IsAssignableFrom<Button>(bar.Items[0]);
			foreach (var (source, open) in new[] { (button, false), (new Button(), true) }) {
				bar.IsOverflowOpen = true;
				bar.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, source));
				// The property itself is false as long as the bar is not shown.
				Assert.Equal(open, bar.ReadLocalValue(ToolBar.IsOverflowOpenProperty));
			}
		} finally {
			SD.TearDownForUnitTests();
		}
	}

	[UIFact]
	public void AToolBarFilledAgainKeepsItsControls()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			CommandBarCustomization.Use(FilePath);
			var owner = new Border();
			var bar = ToolBarService.CreateToolBar(owner, null, TestBar);
			var box = Assert.IsType<TextBox>(bar.Items[2]);
			box.Text = "typed";
			void Change(Action<List<CommandBarItem>> edit)
			{
				CommandBarCustomization.ChangeItems(TestBar, null, (items, _) => edit(items));
				ToolBarService.RefreshToolBar(bar, owner, null, TestBar);
			}
			Change(items => Move(items, "Box", 0));
			Assert.Same(box, bar.Items[0]);
			Assert.Equal(3, bar.Items.Count);
			Change(items => Remove(items, "Box"));
			Assert.Equal(2, bar.Items.Count);
			Assert.Same(box, ToolBarService.FindControl(bar, "Box"));
			Change(items => items.Add(new CommandBarItem { Id = "Box" }));
			Assert.Same(box, bar.Items[2]);
			// One that was removed before the bar is built is made too, because it names itself.
			Change(items => Remove(items, "Box"));
			Assert.IsType<TextBox>(ToolBarService.FindControl(ToolBarService.CreateToolBar(owner, null, TestBar), "Box"));
			// The shortcut of the button is there once, however often the bar is filled.
			Assert.Single(owner.InputBindings.OfType<InputBinding>(), b => b.Gesture is KeyGesture { Key: Key.F12 });
		} finally {
			SD.TearDownForUnitTests();
		}
	}

	[UIFact]
	public void TheMenusAndToolBarsAreBuiltWithTheChanges()
	{
		SD.InitializeForUnitTests();
		try {
			InsertTestAddIn();
			const string menu = TestMenu;
			CommandBarCustomization.Use(FilePath);
			CommandBarCustomization.Change(file => {
				file.Change(menu, ["One", "Two", "Sub"], _ => true, items => {
					Remove(items, "One");
					items.Add(new CommandBarItem { Id = file.NewUserId(), Command = "item:BarTest/Three" });
				});
				file.Change(menu + "/Sub", ["Three"], _ => true, items => items.Clear());
				file.Change("/SharpDevelop/Workbench/ToolBar/BarTest", ["ButtonOne", "Line", "Box"], _ => true, items => { Remove(items, "ButtonOne"); Remove(items, "Box"); });
				file.Strips = new XElement("Strips", new XElement("Strip", new XAttribute("id", "user:9"), new XAttribute("name", "Mine")));
				file.Change("/SharpDevelop/Workbench/ToolBar/user:9", [], _ => true, items => items.Add(new CommandBarItem { Id = file.NewUserId(), Command = "item:BarTest/Three" }));
			});

			var owner = new Border();
			var top = Assert.IsAssignableFrom<MenuItem>(Assert.Single(MenuService.CreateMenuItems(owner, null, "/SharpDevelop/Workbench/MainMenu", "Test", true)));
			MenuService.ExpandSubmenus(top);
			var items = top.Items.OfType<MenuItem>().ToList();
			Assert.Equal(["_Two", "Sub", "T_hree"], items.Select(i => i.Header));
			Assert.Equal("(empty menu)", Assert.Single(items[1].Items.OfType<MenuItem>()).Header);
			Assert.NotNull(items[2].Command);

			var bars = ToolBarService.CreateToolBars(owner, null, CommandBarCustomization.ToolBarPath);
			Assert.Equal(["BarTest", "user:9"], bars.Select(b => (string)b.Tag));
			Assert.IsAssignableFrom<Separator>(Assert.Single(bars[0].Items));
			var added = Assert.IsAssignableFrom<Button>(Assert.Single(bars[1].Items));
			Assert.Equal("Three", Assert.IsType<Label>(added.Content).Content);
			Assert.Equal("Three", added.ToolTip);

			// The shortcuts of the removed items stay.
			var keys = owner.InputBindings.OfType<InputBinding>().Select(b => b.Gesture).OfType<KeyGesture>().Select(g => g.Key).ToList();
			Assert.Contains(Key.F11, keys);
			Assert.Contains(Key.F12, keys);
		} finally {
			SD.TearDownForUnitTests();
		}
	}
}
