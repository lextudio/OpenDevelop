using System.Globalization;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The menu WPF gives its text boxes speaks the language chosen for the IDE.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class TextBoxMenuLanguageTests
{
	[Fact]
	public void TheThreadTakesTheLanguageBackThatWasChosenForTheIde()
	{
		var chosenBefore = CultureInfo.DefaultThreadCurrentUICulture;
		var threadBefore = CultureInfo.CurrentUICulture;
		try {
			CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("de");
			// What .NET does when the asynchronous work that changed the language ends.
			CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");

			TextBoxMenuStyles.UseLanguage();

			Assert.Equal("de", CultureInfo.CurrentUICulture.Name);
		} finally {
			CultureInfo.DefaultThreadCurrentUICulture = chosenBefore;
			CultureInfo.CurrentUICulture = threadBefore;
		}
	}
}
