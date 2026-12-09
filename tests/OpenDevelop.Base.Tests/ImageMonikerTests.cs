using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Resources;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

// VS's ImageMoniker: KnownValues carry VS's KnownMonikers names and name the IDE's copies of their Image Library glyphs.
public class ImageMonikerTests
{
	[Fact]
	public void KnownValues_NameTheIdesVs2026Icons()
	{
		Assert.Equal("KnownMonikers.Save", ImageMoniker.KnownValues.Save.Name);
		Assert.Equal(ImageMoniker.KnownValues.Save, ImageMoniker.Custom("KnownMonikers.Save"));
		Assert.Equal("KnownMonikers.FindSymbol", (string)ImageMoniker.KnownValues.FindSymbol);
	}

	// Every KnownValues name the Visual Studio 2026 Image Library has a glyph for ships in Core.Presentation, under the
	// path PresentationResourceService gives "KnownMonikers.<Name>"; 75 names have no glyph in the library.
	[Fact]
	public void KnownValues_ShipTheirGlyphs()
	{
		var assembly = typeof(ICSharpCode.Core.Presentation.PresentationResourceService).Assembly;
		using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + ".g.resources")!;
		using var reader = new ResourceReader(stream);
		var keys = reader.Cast<DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
		var names = typeof(ImageMoniker.KnownValues).GetProperties(BindingFlags.Public | BindingFlags.Static)
			.Select(p => ((ImageMoniker)p.GetValue(null)!).Name).ToList();
		Assert.Equal(4090, names.Count);
		Assert.All(names, n => Assert.StartsWith(ICSharpCode.Core.Presentation.PresentationResourceService.KnownMonikerPrefix, n));
		var missing = names.Select(n => n.Substring("KnownMonikers.".Length))
			.Where(n => !keys.Contains(("resources/vs2026/" + n + "/" + n + "_16x.xaml").ToLowerInvariant())).ToList();
		Assert.Equal(75, missing.Count);
		Assert.DoesNotContain("Save", missing);
		Assert.DoesNotContain("ImageIcon", missing);
	}

	[Fact]
	public void AString_IsAResourceName()
	{
		ImageMoniker moniker = "Icons.16x16.FindIcon";
		Assert.Equal("Icons.16x16.FindIcon", moniker.ToString());
		Assert.Equal("", default(ImageMoniker).Name);
		Assert.Throws<ArgumentException>(() => ImageMoniker.Custom(" "));
		var command = new CommandConfiguration("x") { Icon = ImageMoniker.KnownValues.Refresh };
		Assert.Equal("KnownMonikers.Refresh", command.Icon?.Name);
		string? none = null;
		Assert.Null(new CommandConfiguration("x") { Icon = none }.Icon);
		Assert.Null(new CommandConfiguration("x") { Icon = "" }.Icon);
		Assert.Equal("Icons.16x16.Console", new CommandConfiguration("x") { Icon = "Icons.16x16.Console" }.Icon?.Name);
	}
}
