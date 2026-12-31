using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.Pads;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Texts that are shown already when the user chooses another language.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class LanguageSwitchTests : IDisposable
{
	string language = "de";
	EventHandler? changed;

	public LanguageSwitchTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) => {
			switch (name) {
				case "get_Language": return language;
				case "add_LanguageChanged": changed += (EventHandler)arguments[0]!; return null;
				case "remove_LanguageChanged": changed -= (EventHandler)arguments[0]!; return null;
				case "GetString": return language + ":" + ((string)arguments[0]!).Split("CompilerMessages.")[^1] + (((string)arguments[0]!).Contains("Count") ? " ${Count}" : "");
				default: return null;
			}
		}));
	}

	public void Dispose() => SD.TearDownForUnitTests();

	[Fact]
	public void TheResultOfABuildIsInOneLanguage()
	{
		var results = new BuildResults { Result = BuildResultCode.Error };
		results.Add(new BuildError("a.cs", "x"));
		Assert.Equal("de:BuildFailed de:ErrorCount.One 1", results.StatusText);
		language = "ru";
		Assert.Equal("ru:BuildFailed ru:ErrorCount.One 1", results.StatusText);
	}

	[UIFact]
	public void ALabelOfADebuggerWindowFollowsTheLanguage()
	{
		var label = new Label().Localized(ContentControl.ContentProperty, "${res:Global.Location}");
		var column = new GridViewColumn().Localized(GridViewColumn.HeaderProperty, "${res:Global.Location}");
		Assert.Equal("de:Global.Location", label.Content);
		Assert.Equal("de:Global.Location", column.Header);

		language = "ru";
		changed!(null, EventArgs.Empty);
		Assert.Equal("ru:Global.Location", label.Content);
		Assert.Equal("ru:Global.Location", column.Header);
	}
}
