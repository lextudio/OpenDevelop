using System;
using System.Linq;
using System.Reflection;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A layout file names the pads by their ids, so an id must be the same in every language of the interface.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class PadContentIdTests : IDisposable
{
	public void Dispose() => SD.TearDownForUnitTests();

	static readonly Assembly Ide = Assembly.Load("OpenDevelop");

	/// <summary>
	/// The pads of the IDE itself; those of add-ins have the name of their class as id (PadPaneModel). Projects and Output are
	/// left out: they need the services and the tool bars of a running IDE.
	/// </summary>
	public static TheoryData<string> Pads => new(Ide.GetTypes()
		.Where(type => type.IsSubclassOf(typeof(ToolPaneModel)) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null
			&& type.Name is not ("ProjectBrowserViewModel" or "CompilerMessageViewViewModel"))
		.Select(type => type.Name));

	[UITheory]
	[MemberData(nameof(Pads))]
	public void TheIdOfAPad_IsNotItsTranslatedTitle(string pad)
	{
		var model = Create(pad);

		Assert.False(string.IsNullOrEmpty(model.ContentId));
		Assert.NotEqual(model.Title, model.ContentId);
	}

	[UIFact]
	public void ALayoutWithTheTranslatedTitleOfTheOutline_StillFindsIt()
	{
		var outline = Create("OutlineViewModel");
		var panes = new[] { Create("TaskListViewModel"), outline };
		var find = Ide.GetType("ICSharpCode.SharpDevelop.Workbench.DockWorkspace", throwOnError: true)!
			.GetMethod("FindSavedPane", BindingFlags.Static | BindingFlags.NonPublic)!;
		object? Find(string savedId) => find.Invoke(null, [panes, savedId]);

		Assert.Same(outline, Find("Outline"));
		Assert.Same(outline, Find("text of Pad.Outline.Title"));
		Assert.Null(Find("text of Pad.TaskList.Title"));
	}

	static ToolPaneModel Create(string pad)
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) =>
			name == "GetString" ? "text of " + arguments[0] : null));
		return (ToolPaneModel)Activator.CreateInstance(Ide.GetTypes().Single(type => type.Name == pad))!;
	}
}
