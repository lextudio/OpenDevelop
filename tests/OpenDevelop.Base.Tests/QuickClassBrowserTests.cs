// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Reflection;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The class and member boxes above the source.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class QuickClassBrowserTests
{
	[Fact]
	public void ANewTextSelectsTheItemsAtTheCaret_AlsoWhileAnotherViewIsActive()
		=> WpfTestChild.Run("-method", "*QuickClassBrowserChildTests.ANewTextSelectsTheItemsAtTheCaret_AlsoWhileAnotherViewIsActive");
}

[Collection(ProcessWideStateCollection.Name)]
public sealed class QuickClassBrowserChildTests : IDisposable
{
	public void Dispose() => SD.TearDownForUnitTests();

	static DocumentOutlineNode Node(string name, string kind, int from, int to, params DocumentOutlineNode[] children)
	{
		var span = new TextSpan(new TextPosition(from, 1), new TextPosition(to, 20));
		return new DocumentOutlineNode(name, kind, span, children);
	}

	[UIFact]
	public void ANewTextSelectsTheItemsAtTheCaret_AlsoWhileAnotherViewIsActive()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by QuickClassBrowserTests in a fresh process.");
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, IconBarOutlineTests.RunsAtOnce>());
		// The active view is a design: it has no text editor.
		SD.Services.AddService(typeof(IWorkbench), FileChangeWatcherTests.Answering<IWorkbench>.Create((_, _) => null));
		SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((_, _) => null));
		var service = new FakeLanguageService { Outline = [Node("Form1", "Class", 1, 4, Node("Load", "Method", 2, 3))] };
		var registry = new LanguageServiceRegistry();
		using var registration = registry.RegisterExtension(".cs", service);
		SD.Services.AddService(typeof(LanguageServiceRegistry), registry);
		var editor = new TextEditor { Text = "class Form1 {\n  void Load() {\n  }\n}\n" };
		editor.CaretOffset = editor.Document.GetOffset(2, 5);
		var bar = new QuickClassBrowser { Editor = () => editor };
		string Shown(string box) => ((ComboBox)bar.FindName(box)).SelectedItem?.ToString() ?? "";

		bar.Update(FileName.Create("/tmp/Form1.cs"));
		Assert.Equal(("Form1", "Load"), (Shown("classComboBox"), Shown("membersComboBox")));

		service.Outline = [Node("Form1", "Class", 1, 4, Node("Opened", "Method", 2, 3))];
		bar.Update(FileName.Create("/tmp/Form1.cs"));
		Assert.Equal(("Form1", "Opened"), (Shown("classComboBox"), Shown("membersComboBox")));

		bar.Update(FileName.Create("/tmp/Main.cs"));
		Assert.Equal(("Form1", "Opened"), (Shown("classComboBox"), Shown("membersComboBox")));
		Assert.Equal(3, service.UpsertDocumentCallCount);
	}
}