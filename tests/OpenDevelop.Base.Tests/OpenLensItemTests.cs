using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class OpenLensItemTests
{
	static OpenLensItem Item(string title, string? icon = null) =>
		new("p", "l", "a", 0, new OpenLensPresentation(title, IconKey: icon), null, null, IsResolved: true);

	[Fact]
	public void AnItemWithATitleOrAnIcon_HasContent()
	{
		Assert.True(Item("2 references").HasContent);
		Assert.True(Item("", "UnitTesting.Status.Passed").HasContent);
		Assert.True(Item("...").HasContent); // the pending placeholder keeps its place until it resolves
	}

	[Fact]
	public void AnExtensionLensThatResolvedToNoText_HasNoContent()
	{
		// ExtensionCodeLensProvider resolves a lens with nothing to say (the Git lens of a file without history) to an
		// empty title; the row must not show "2 references |" for it.
		Assert.False(Item("").HasContent);
		Assert.False(Item("  ").HasContent);
	}
}

public class ExtensionCodeLensOrderTests
{
	[Fact]
	public void ANegativePriority_PutsTheProviderBeforeTheBuiltInLenses()
	{
		// The built-in references lens has Order 0 (LanguageOpenLensProvider); the test status button asks for -1 to lead.
		Assert.True(new ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider(typeof(object), priority: -1).Order < 0);
		Assert.Equal(1004, new ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider(typeof(object), priority: 4).Order);
		Assert.Equal(1000, new ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider(typeof(object)).Order);
	}
}
