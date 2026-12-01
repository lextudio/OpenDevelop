using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using ICSharpCode.Core.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class PresentationResourceServiceTests
{
	[UIFact]
	public void StartPageMenuIcon_ResolvesToTheBundledHomeGlyph()
	{
		if (Application.Current == null)
			_ = new Application();

		// The manifest is the input: reverting its icon to BrowserWindow must fail this test.
		string manifest = Path.Combine(ProductCopyrightTests.RepositoryRoot(),
			"src", "AddIns", "Misc", "StartPage", "Project", "StartPage.addin");
		XElement item = XDocument.Load(manifest).Descendants("MenuItem")
			.Single(e => (string?)e.Attribute("id") == "ShowStartPage");
		string icon = (string?)item.Attribute("icon") ?? throw new InvalidOperationException("ShowStartPage has no icon.");

		ImageSource resolved = PresentationResourceService.GetBitmapSource(icon);
		ImageSource home = PresentationResourceService.GetBitmapSource("Icons.16x16.Home");
		ImageSource application = PresentationResourceService.GetBitmapSource("Icons.16x16.BrowserWindow");
		Assert.NotNull(resolved);
		Assert.NotNull(home);
		Assert.NotNull(application);

		// Pin the alias target: same pixels as the VS2026 Home glyph, different from the generic Application glyph.
		Assert.Equal(Pixels(home), Pixels(resolved));
		Assert.NotEqual(Pixels(application), Pixels(resolved));
	}

	static byte[] Pixels(ImageSource source)
	{
		var visual = new DrawingVisual();
		using (DrawingContext context = visual.RenderOpen())
			context.DrawImage(source, new Rect(0, 0, 16, 16));
		var target = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
		target.Render(visual);
		var buffer = new byte[16 * 4 * 16];
		target.CopyPixels(buffer, 16 * 4, 0);
		return buffer;
	}
}
