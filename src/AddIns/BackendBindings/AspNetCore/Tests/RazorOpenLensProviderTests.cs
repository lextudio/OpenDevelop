using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorOpenLensProviderTests
{
	[Theory]
	[InlineData("Page.razor")]
	[InlineData("Index.cshtml")]
	public void RazorProvidersRecognizeRazorDocuments(string fileName)
	{
		var context = new OpenLensDocumentContext(
			new DocumentId(fileName), fileName, 1, _ => 0);
		var extension = System.IO.Path.GetExtension(fileName);
		Assert.True(new LanguageOpenLensAnchorProvider("Razor", extension).CanHandle(context));
		Assert.True(new LanguageOpenLensProvider("Razor", extension).CanHandle(context));
	}

	[Fact]
	public void RazorProvidersRejectCSharpDocuments()
	{
		var context = new OpenLensDocumentContext(
			new DocumentId("Program.cs"), "Program.cs", 1, _ => 0);
		Assert.False(new LanguageOpenLensAnchorProvider("Razor", ".razor").CanHandle(context));
		Assert.False(new LanguageOpenLensProvider("Razor", ".cshtml").CanHandle(context));
	}
}
