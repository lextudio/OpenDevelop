using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ICommand = System.Windows.Input.ICommand;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using Xunit;
using Properties = ICSharpCode.Core.Properties;

namespace OpenDevelop.Base.Tests;

/// <summary>A [Contribution] Walkthrough from its declaration through the manifest to what the IDE's views read.</summary>
[Collection(ProcessWideStateCollection.Name)] // conditions are evaluated in the process-wide add-in tree
public sealed class WalkthroughTests : IDisposable
{
	public WalkthroughTests() => SD.InitializeForUnitTests();

	public void Dispose() => SD.TearDownForUnitTests();

	const string Owner = "Test.Extension";

	[Contribution]
	public sealed class StepCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Step") {
			EnabledWhen = ActivationConstraint.ClientContext("Test.Enabled", "true"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public static Walkthrough Declared { get; } = new("declared", "%Declared.Title%", "All of it",
		new WalkthroughStep("run", "Run", "Runs <it> & more") { Action = WalkthroughAction.Command<StepCommand>("%Declared.Run%") });

	static Walkthrough Sample => new("first", "First steps", "Learn it",
		new WalkthroughStep("open", "Open", "Open a solution") {
			CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists) & !ActivationConstraint.ClientContext("Test.Busy", "true"),
			Picture = "Resources/open.png", PictureDescription = "The menu",
		},
		new WalkthroughStep("read", "Read", "Read more") { Action = WalkthroughAction.Open("Web page", "https://example.org/a") },
		new WalkthroughStep("run", "Run", "Run it") { Action = WalkthroughAction.Command<StepCommand>("Run now") }) {
		VisibleWhen = !ActivationConstraint.ClientContext("Test.Hidden", "true"), Order = 5,
	};

	// The IDE's conditions, true while the set holds their key.
	sealed class Facts : IConditionEvaluator
	{
		public readonly HashSet<string> True = new();

		public bool IsValid(object parameter, Condition condition) => condition.Name switch {
			"SolutionOpen" => True.Contains("SolutionOpen"),
			"ExtensionClientContext" => True.Contains(condition.Properties["key"]),
			_ => false, // no command has set a state
		};
	}

	static XElement Item(Walkthrough walkthrough, bool picture = true) => AddInManifestGenerator.WalkthroughItem(walkthrough, Owner,
		type => type == typeof(StepCommand) ? new StepCommand().CommandConfiguration : null, _ => picture);

	static WalkthroughService Load(Facts facts, Properties properties, params Walkthrough[] walkthroughs)
	{
		SD.InitializeForUnitTests(); // a new tree, as after a restart
		var tree = (AddInTreeImpl)SD.GetRequiredService<IAddInTree>();
		foreach (string name in new[] { "SolutionOpen", "ExtensionClientContext", "ExtensionCommandState" })
			Assert.True(tree.ConditionEvaluators.TryAdd(name, facts));
		var manifest = new XElement("AddIn", new XAttribute("name", "Test"), new XElement("Manifest", new XElement("Identity", new XAttribute("name", Owner), new XAttribute("version", "1.0"))),
			new XElement("Path", new XAttribute("name", WalkthroughService.Path), walkthroughs.Select(w => Item(w))));
		// Through the text, as the IDE reads it: the conditions are XML inside attributes.
		AddIn addIn = AddIn.Load(tree, new StringReader(manifest.ToString()));
		addIn.Enabled = true;
		tree.InsertAddIn(addIn);
		return new WalkthroughService(() => tree.GetTreeNode(WalkthroughService.Path).Codons, codon => tree.GetTreeNode(WalkthroughService.Path + "/" + codon.Id).Codons, properties);
	}

	[Fact]
	public void TheManifest_ListsADeclaredWalkthrough_WithLocalizedTexts()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(WalkthroughTests).Assembly).Root!;
		XElement path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == WalkthroughService.Path);
		XElement item = Assert.Single(path.Elements("Walkthrough"));
		Assert.EndsWith(".declared", (string?)item.Attribute("id"));
		XElement step = Assert.Single(item.Elements("Step"));
		Assert.Equal(("${res:Declared.Title}", "${res:Declared.Run}", "Runs <it> & more", typeof(StepCommand).FullName),
			((string?)item.Attribute("title"), (string?)step.Attribute("label"), (string?)step.Attribute("text"), (string?)step.Attribute("class")));
	}

	[Fact]
	public void TheBuild_RefusesWhatTheIdeCouldNotShow()
	{
		Walkthrough With(WalkthroughStep step) => new("w", "T", "D", step);
		Assert.Throws<InvalidOperationException>(() => Item(Sample, picture: false));
		Assert.Throws<InvalidOperationException>(() => Item(With(new("a", "A", "") { Picture = "../a.png" })));
		Assert.Throws<InvalidOperationException>(() => Item(With(new("a", "A", "") { Action = WalkthroughAction.Command<ExtensionCommandFactoryTests.RecordingCommand>("Run") })));
		Assert.Throws<ArgumentException>(() => new Walkthrough("w", "T", "D"));
		Assert.Throws<ArgumentException>(() => new Walkthrough("w", "T", "D", new WalkthroughStep("a", "A", ""), new WalkthroughStep("a", "B", "")));
		Assert.Throws<ArgumentException>(() => new WalkthroughStep("a/b", "A", ""));
		Assert.Throws<ArgumentException>(() => WalkthroughAction.Open("Open", "file:///etc/hosts"));
	}

	[Fact]
	public void TheGroups_AreInTheOrderOfTheIde_ThenThoseOfExtensions_ThenTheRest()
	{
		static Walkthrough In(string id, int order, WalkthroughGroup? group) => new(id, "T", "D", new WalkthroughStep("a", "A", "")) { Order = order, Group = group };
		Walkthrough[] walkthroughs = [
			In("rest", 1, null), In("own", 2, WalkthroughGroup.Custom("Games")), In("tools", 3, WalkthroughGroup.ToolsAndExtensions),
			In("second", 5, WalkthroughGroup.StartHere), In("first", 4, WalkthroughGroup.StartHere), In("own2", 6, WalkthroughGroup.Custom("Games")),
		];
		var properties = new Properties();
		WalkthroughService service = Load(new Facts(), properties, walkthroughs);

		static string[] Ids(WalkthroughItemGroup group) => group.Walkthroughs.Select(w => w.Id[(Owner.Length + 1)..]).ToArray();
		Assert.Equal([["first", "second"], ["tools"], ["own", "own2"], ["rest"]], service.Groups.Select(Ids));
		Assert.Equal("Games", service.Groups[2].Title);
		// The list without groups, from which the Start Page takes its cards, is as it was.
		Assert.Equal([1, 2, 3, 4, 5, 6], service.Walkthroughs.Select(w => walkthroughs.Single(d => w.Id == Owner + "." + d.Id).Order));

		service.Groups[0].Walkthroughs[1].Steps[0].IsDone = true;
		service.Groups[2].IsCollapsed = true;
		service = Load(new Facts(), properties, walkthroughs);
		Assert.Equal([1, 0, 0, 0], service.Groups.Select(group => group.DoneCount));
		Assert.Equal([false, false, true, false], service.Groups.Select(group => group.IsCollapsed));
		service.Groups[2].IsCollapsed = false;
		Assert.DoesNotContain(service.Groups, group => group.IsCollapsed);
	}

	[Fact]
	public void AStepIsDone_OnceItsConditionWasTrue_AndStaysDone()
	{
		var facts = new Facts();
		var properties = new Properties();
		WalkthroughService service = Load(facts, properties, Sample);
		int changes = 0;
		service.Changed += (_, _) => changes++;
		WalkthroughItem walkthrough = service.Open = Assert.Single(service.Walkthroughs);
		Assert.Equal((Owner + ".first", "First steps", "Learn it", 3), (walkthrough.Id, walkthrough.Title, walkthrough.Description, walkthrough.Steps.Count));
		WalkthroughStepItem open = walkthrough.Steps[0];
		Assert.Equal(("Open a solution", "The menu", (string?)null, (ICommand?)null), (open.Text, open.PictureDescription, open.ActionText, open.ActionCommand));

		facts.True.UnionWith(new[] { "SolutionOpen", "Test.Busy" });
		service.Refresh();
		Assert.False(open.IsDone); // both parts of the condition count
		Assert.Equal(0, changes);
		facts.True.Remove("Test.Busy");
		service.Refresh();
		Assert.True(open.IsDone);
		Assert.Equal((1, 1), (changes, walkthrough.DoneCount));
		facts.True.Clear();
		service.Refresh();
		Assert.True(open.IsDone);
		Assert.True(Load(facts, properties, Sample).Walkthroughs[0].Steps[0].IsDone); // kept for the next start
	}

	[Fact]
	public void OnlyTheOpenWalkthrough_FollowsWhatHappens()
	{
		var facts = new Facts { True = { "SolutionOpen" } };
		WalkthroughService service = Load(facts, new Properties(), Sample, new Walkthrough("second", "Second", "",
			new WalkthroughStep("open", "Open", "") { CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists) }));
		WalkthroughItem second = service.Walkthroughs[0], first = service.Walkthroughs[1]; // by their order
		Assert.Equal((Owner + ".second", Owner + ".first"), (second.Id, first.Id));

		service.Refresh();
		Assert.Equal((0, 0), (first.DoneCount, second.DoneCount)); // the list is shown
		service.Open = first;
		service.Refresh();
		Assert.Equal((1, 0), (first.DoneCount, second.DoneCount));
	}

	[Fact]
	public void TheUsersMark_GoesBeforeTheCondition()
	{
		var facts = new Facts { True = { "SolutionOpen" } };
		var properties = new Properties();
		WalkthroughService service = Load(facts, properties, Sample);
		service.Open = service.Walkthroughs[0];
		WalkthroughStepItem open = service.Open.Steps[0];
		service.Refresh();
		open.IsDone = false;
		service.Refresh();
		Assert.False(open.IsDone);
		service = Load(facts, properties, Sample); // also after a restart
		service.Open = service.Walkthroughs[0];
		open = service.Open.Steps[0];
		service.Refresh();
		Assert.False(open.IsDone);
		facts.True.Clear();
		service.Refresh();
		facts.True.Add("SolutionOpen");
		service.Refresh();
		Assert.True(open.IsDone); // done again
	}

	[Fact]
	public void AButton_MarksItsStep_OnlyWhenItCouldStart()
	{
		var facts = new Facts();
		WalkthroughService service = Load(facts, new Properties(), Sample);
		WalkthroughStepItem read = service.Walkthroughs[0].Steps[1], run = service.Walkthroughs[0].Steps[2];
		Assert.False(run.ActionCommand.CanExecute(null)); // the command's EnabledWhen is false
		run.ActionCommand.Execute(null);
		Assert.False(run.IsDone);

		var opened = new List<string>();
		Func<string, ICommand> before = CommandWrapper.LinkCommandCreator;
		CommandWrapper.LinkCommandCreator = link => new Link(() => opened.Add(link));
		try {
			Assert.Equal("Web page", read.ActionText);
			read.ActionCommand.Execute(null);
		} finally {
			CommandWrapper.LinkCommandCreator = before;
		}
		Assert.Equal("https://example.org/a", Assert.Single(opened));
		Assert.True(read.IsDone);
	}

	[Fact]
	public void WhatAnotherCommandDid_MarksTheStepWithThatButton_InTheOpenWalkthroughOnly()
	{
		var facts = new Facts();
		WalkthroughService service = Load(facts, new Properties(), Sample, new Walkthrough("early", "Early", "",
			new WalkthroughStep("run", "Run", "") { Action = WalkthroughAction.Command<StepCommand>("Run now") },
			new WalkthroughStep("condition", "Run", "") { Action = WalkthroughAction.Command<StepCommand>("Run now"), CompletedWhen = ActivationConstraint.ClientContext("Test.Busy", "true") }) { Order = 1 });
		service.MarkAction(typeof(StepCommand)); // none is open
		service.Open = service.Walkthroughs[0];
		service.MarkAction(typeof(string));
		Assert.All(service.Walkthroughs.SelectMany(w => w.Steps), step => Assert.False(step.IsDone));

		service.MarkAction(typeof(StepCommand));
		Assert.Equal(new[] { true, false }, service.Open.Steps.Select(s => s.IsDone)); // the second one waits for its condition
		Assert.Equal(0, service.Walkthroughs[1].DoneCount);
	}

	[Fact]
	public void TheList_FollowsVisibleWhenAndOrder()
	{
		var facts = new Facts();
		WalkthroughService service = Load(facts, new Properties(), Sample, new Walkthrough("early", "Early", "", new WalkthroughStep("a", "A", "")) { Order = 1 });
		int changes = 0;
		service.Changed += (_, _) => changes++;
		service.Refresh();
		Assert.Equal(new[] { Owner + ".early", Owner + ".first" }, service.Walkthroughs.Select(w => w.Id));
		facts.True.Add("Test.Hidden");
		service.Refresh();
		Assert.Equal(Owner + ".early", Assert.Single(service.Walkthroughs).Id);
		Assert.Equal(1, changes);
	}

	sealed class Link(Action open) : ICommand
	{
		public event EventHandler? CanExecuteChanged { add { } remove { } }

		public bool CanExecute(object? parameter) => true;

		public void Execute(object? parameter) => open();
	}
}
