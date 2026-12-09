using System;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

// VS's ImageMoniker: KnownValues carry VS's KnownMonikers names and resolve to the IDE's Icons.16x16 resources.
public class ImageMonikerTests
{
	[Fact]
	public void KnownValues_NameTheIdesVs2026Icons()
	{
		Assert.Equal("Icons.16x16.Save", ImageMoniker.KnownValues.Save.Name);
		Assert.Equal(ImageMoniker.KnownValues.Save, ImageMoniker.Custom("Icons.16x16.Save"));
		Assert.Equal("Icons.16x16.FindSymbol", (string)ImageMoniker.KnownValues.FindSymbol);
	}

	[Fact]
	public void AString_IsAResourceName()
	{
		ImageMoniker moniker = "Icons.16x16.FindIcon";
		Assert.Equal("Icons.16x16.FindIcon", moniker.ToString());
		Assert.Equal("", default(ImageMoniker).Name);
		Assert.Throws<ArgumentException>(() => ImageMoniker.Custom(" "));
		var command = new CommandConfiguration("x") { Icon = ImageMoniker.KnownValues.Refresh };
		Assert.Equal("Icons.16x16.Refresh", command.Icon?.Name);
		string? none = null;
		Assert.Null(new CommandConfiguration("x") { Icon = none }.Icon);
		Assert.Null(new CommandConfiguration("x") { Icon = "" }.Icon);
		Assert.Equal("Icons.16x16.Console", new CommandConfiguration("x") { Icon = "Icons.16x16.Console" }.Icon?.Name);
	}
}
