using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.RegularExpressions;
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

		// The command's declaration is the input (the add-in manifest is generated from it): reverting its icon to
		// BrowserWindow must fail this test.
		string declaration = File.ReadAllText(Path.Combine(ProductCopyrightTests.RepositoryRoot(),
			"src", "AddIns", "Misc", "StartPage", "Project", "Src", "StartPageExtension.cs"));
		Match command = Regex.Match(declaration,
			@"class ShowStartPageCommand\b.*?\bIcon\s*=\s*""(?<icon>[^""]+)""", RegexOptions.Singleline);
		Assert.True(command.Success, "ShowStartPageCommand declares no icon.");
		string icon = command.Groups["icon"].Value;

		ImageSource resolved = PresentationResourceService.GetBitmapSource(icon);
		ImageSource home = PresentationResourceService.GetBitmapSource("Icons.16x16.Home");
		ImageSource application = PresentationResourceService.GetBitmapSource("Icons.16x16.BrowserWindow");
		Assert.NotNull(resolved);
		Assert.NotNull(home);
		Assert.NotNull(application);

		// Pin the alias target: same pixels as the VS2026 Home glyph, different from the generic Application glyph.
		Assert.Equal(Pixels(home), Pixels(resolved));
		Assert.NotEqual(Pixels(application), Pixels(resolved));

		// In this test because rendering on a second test's UI thread fails ("Cache raster policy belongs to its
		// creating source thread"). An extension's ImageMoniker.KnownValues name (KnownMonikers.<Name>) is that Image
		// Library glyph, untouched by the older naming rules: Icons.16x16.ImageIcon drops its "Icon" suffix and draws Image.
		ImageSource imageIcon = PresentationResourceService.GetBitmapSource("KnownMonikers.ImageIcon");
		ImageSource image = PresentationResourceService.GetBitmapSource("KnownMonikers.Image");
		ImageSource legacy = PresentationResourceService.GetBitmapSource("Icons.16x16.ImageIcon");
		Assert.NotNull(imageIcon);
		Assert.NotNull(image);
		Assert.Equal(Pixels(image), Pixels(legacy));
		Assert.NotEqual(Pixels(image), Pixels(imageIcon));
		// A name without a file is answered without an exception, also not a caught one: the designers ask for the names of the user's types.
		var thrown = new List<Exception>();
		int thread = Environment.CurrentManagedThreadId;
		EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> record = (_, e) => {
			if (Environment.CurrentManagedThreadId == thread)
				thrown.Add(e.Exception);
		};
		AppDomain.CurrentDomain.FirstChanceException += record;
		try {
			Assert.Null(PresentationResourceService.GetBitmapSource("KnownMonikers.NoSuchGlyph"));
		} finally {
			AppDomain.CurrentDomain.FirstChanceException -= record;
		}
		Assert.Empty(thrown);
	}

	[UIFact]
	public void VectorGlyphs_KeepTheirSixteenPixelArtboard()
	{
		if (Application.Current == null)
			_ = new Application();

		// VS2026 glyphs (a Path on a 16x16 Canvas) must come out as big as their artboard, like the VS2017 ones
		// (whose drawing starts with a transparent 16x16 rectangle). Sized by their paths alone, the narrow step
		// glyphs made narrow toolbar buttons and the two Run triangles rendered at different sizes.
		foreach (string name in new[] {
			"Icons.16x16.RunProgramIcon",
			"Icons.16x16.Debug.StartWithoutDebugging",
			"Icons.16x16.Debug.StepInto",
			"Icons.16x16.Debug.StepOver",
			"Icons.16x16.Debug.StepOut",
		}) {
			ImageSource source = PresentationResourceService.GetBitmapSource(name);
			Assert.NotNull(source);
			// Rounded: some VS2017 drawings overhang their artboard by a few ten-thousandths of a pixel.
			Assert.Equal((name, 16.0, 16.0), (name, Math.Round(source.Width, 2), Math.Round(source.Height, 2)));
		}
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
