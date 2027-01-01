using System.Reflection;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A saved layout brings a pad back by making it visible, without Show(); the pad stayed empty then.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class RestoredPadTests : IDisposable
{
	public void Dispose() => SD.TearDownForUnitTests();

	static readonly Assembly Ide = Assembly.Load("OpenDevelop");

	[UITheory]
	[InlineData("OutlineViewModel")]
	[InlineData("DefinitionViewViewModel")]
	[InlineData("SearchResultsPadViewModel")]
	[InlineData("BookmarkPadViewModel")]
	public void ThePadStartsItsWorkWhenItsContentIsLoaded(string pad)
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) =>
			name == "GetString" ? "text of " + arguments[0] : null));
		var model = (ToolPaneModel)Activator.CreateInstance(Ide.GetTypes().Single(type => type.Name == pad))!;
		var asked = new List<Type>();
		SD.Services.RemoveService(typeof(IWorkbench));
		SD.Services.AddService(typeof(IWorkbench), (_, type) => { asked.Add(type); return null!; });
		SD.Services.RemoveService(typeof(IParserService));
		SD.Services.AddService(typeof(IParserService), (_, type) => { asked.Add(type); return null!; });

		model.IsVisible = true;
		Assert.Empty(asked);
		((FrameworkElement)model.Content).RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

		// The first thing it needs; without the rest of an IDE it goes no further.
		Assert.Single(asked);
	}
}
