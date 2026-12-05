using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenDevelop.Terminal;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// ProGPU's RenderTargetBitmap raster policy is process-wide and owned by the first thread that
/// uses it. The main test host already renders a bitmap in PresentationResourceServiceTests, so a
/// second rendering test on another UIFact thread fails. Run the two typography render checks in a
/// fresh process instead: one UIFact thread, one raster policy, and the main host is untouched.
/// </summary>
internal static class TypographyRenderChild
{
	public static void Run(string mode)
	{
		string host = Environment.ProcessPath!;
		Assert.True(File.Exists(host), host);
		var start = new ProcessStartInfo(host)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase)) {
			start.ArgumentList.Add("exec");
			start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
		}
		// The Base test host is xUnit v3 / Microsoft.Testing.Platform v1, whose apphost accepts
		// single-dash simple filters (-class/-method); --filter-method is a `dotnet test` alias.
		start.ArgumentList.Add("-class");
		start.ArgumentList.Add("*TypographyRenderingChildTests*");
		start.Environment["LIBREWPF_TYPOGRAPHY_CHILD"] = mode;
		start.Environment["DOTNET_ROLL_FORWARD"] = "LatestMajor";

		using Process process = Process.Start(start)!;
		Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
		Task<string> errorTask = process.StandardError.ReadToEndAsync();
		bool exited = process.WaitForExit(180_000);
		string output = outputTask.GetAwaiter().GetResult();
		string error = errorTask.GetAwaiter().GetResult();
		Assert.True(exited, "The typography render child timed out.");
		Assert.True(process.ExitCode == 0, "The typography render child failed." + Environment.NewLine + output + Environment.NewLine + error);
	}
}

public sealed class TypographyRenderingChildTests
{
	[UIFact]
	public void TypographyRenderingChild_render_samples()
	{
		string mode = Environment.GetEnvironmentVariable("LIBREWPF_TYPOGRAPHY_CHILD") ?? "";
		if (mode.Length == 0)
			Assert.Skip("Run only by the typography rendering parent tests in a fresh process.");
		if (mode == "cjk") {
			RenderCjk();
			return;
		}
		if (mode == "terminal") {
			RenderTerminal();
			return;
		}
		if (mode == "maple") {
			RenderMapleFallback();
			return;
		}
		Assert.True(false, "Unknown typography render mode: " + mode);
	}

	static string FontDirectory(string family)
	{
		var root = new DirectoryInfo(AppContext.BaseDirectory);
		while (root != null && !File.Exists(Path.Combine(root.FullName, "data", "fonts", family, family + "-Regular.ttf")))
			root = root.Parent;
		Assert.NotNull(root);
		return Path.Combine(root!.FullName, "data", "fonts", family);
	}

	static void RenderCjk()
	{
		var folder = FontDirectory("OpenMono");
		// Render through the chain the IDE draws with (OpenMono, then the bundled Maple Mono CN), not bare OpenMono: a bare
		// family falls back to whatever CJK font the OS has, and a hosted Linux runner has none, so the check measured the
		// machine instead of the product. Application fonts must be added before the first font lookup.
		ApplicationFonts.AddDirectory(Directory.GetParent(folder)!.FullName);
		var openMono = new Typeface(new FontFamily(new Uri(folder + Path.DirectorySeparatorChar), "./#OpenMono"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
		Assert.True(openMono.TryGetGlyphTypeface(out var glyphs));
		Assert.False(glyphs.CharacterToGlyphMap.ContainsKey('中'));
		var typeface = new Typeface(new FontFamily(FontService.RenderingFamilyName(FontService.OpenMonoFamily)), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

		byte[] Render(string text)
		{
			var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 64, Brushes.Black, 1);
			var visual = new DrawingVisual();
			using (var dc = visual.RenderOpen()) {
				dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 100, 100));
				dc.DrawText(formatted, new Point(4, 4));
			}
			var bitmap = new RenderTargetBitmap(100, 100, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(visual);
			var pixels = new byte[100 * 100 * 4];
			bitmap.CopyPixels(pixels, 400, 0);
			return pixels;
		}
		int CenterInk(byte[] pixels)
		{
			var ink = Enumerable.Range(0, 10000).Where(i => pixels[i * 4] < 200).ToArray();
			Assert.NotEmpty(ink);
			int left = ink.Min(i => i % 100), right = ink.Max(i => i % 100);
			int top = ink.Min(i => i / 100), bottom = ink.Max(i => i / 100);
			return ink.Count(i => i % 100 >= left + (right - left) * 35 / 100 && i % 100 <= left + (right - left) * 65 / 100
				&& i / 100 >= top + (bottom - top) * 35 / 100 && i / 100 <= top + (bottom - top) * 65 / 100);
		}
		var chinese = Render("中");
		var missing = Render("\U0010FFFF");
		Assert.False(chinese.SequenceEqual(missing));
		Assert.True(CenterInk(chinese) > CenterInk(missing), "The CJK fallback should have the central stroke of 中 rather than an empty box.");
	}

	static void RenderMapleFallback()
	{
		var root = Directory.GetParent(FontDirectory("OpenMono"))!.FullName;
		ApplicationFonts.AddDirectory(root);
		foreach (var (name, text) in new[] { (FontService.OpenMonoFamily, "A中B"), (FontService.TerminalDefaultFamily, "A中B") }) {
			var family = new FontFamily(FontService.RenderingFamilyName(name));
			foreach (var weight in new[] { FontWeights.Normal, FontWeights.Bold }) {
				var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
				var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 64, Brushes.Black, 1);
				var visual = new DrawingVisual();
				using (var dc = visual.RenderOpen()) dc.DrawText(formatted, new Point());
				var files = new System.Collections.Generic.List<string>();
				void Walk(Drawing drawing) {
					if (drawing is GlyphRunDrawing run) files.Add(Path.GetFileName(run.GlyphRun.GlyphTypeface.FontUri.LocalPath));
					if (drawing is DrawingGroup group) foreach (var child in group.Children) Walk(child);
				}
				Walk(visual.Drawing);
				// Native Windows WPF's DrawText yields no GlyphRunDrawing to inspect, so the per-glyph font
				// check only runs where LibreWPF exposes the glyph runs; the width check below runs everywhere.
				if (files.Count > 0) {
					Assert.Equal(3, files.Count);
					Assert.StartsWith(name == FontService.OpenMonoFamily ? "OpenMono-" : "OpenMonoNerd-", files[0]);
					Assert.StartsWith("MapleMono-CN-", files[1]);
					Assert.Equal(files[0], files[2]);
				}
				var latin = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 64, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
				var chinese = new FormattedText("中", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 64, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
				Assert.Equal(latin * 2, chinese, 2);
			}
		}
	}

	static void RenderTerminal()
	{
		var folder = FontDirectory("OpenMonoNerd");
		var family = new FontFamily(new Uri(folder + Path.DirectorySeparatorChar), "./#OpenMono Nerd");
		var regular = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
		var bold = new Typeface(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
		var italic = new Typeface(family, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);
		var boldItalic = new Typeface(family, FontStyles.Italic, FontWeights.Bold, FontStretches.Normal);
		byte[] Render(CellFlags flags)
		{
			var visual = new DrawingVisual();
			using (var dc = visual.RenderOpen()) {
				dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 240, 70));
				TerminalTextRenderer.Draw(dc, "Terminal fi", new Point(4, 4), flags, regular, bold, italic, boldItalic, 36, Brushes.Black, 1);
			}
			var bitmap = new RenderTargetBitmap(240, 70, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(visual);
			var pixels = new byte[240 * 70 * 4];
			bitmap.CopyPixels(pixels, 240 * 4, 0);
			return pixels;
		}
		long Darkness(byte[] pixels) => pixels.Where((_, index) => index % 4 == 0).Sum(value => (long)(255 - value));
		var normal = Render(CellFlags.None);
		var heavy = Render(CellFlags.Bold);
		var slanted = Render(CellFlags.Italic);
		var heavySlanted = Render(CellFlags.Bold | CellFlags.Italic);
		var faint = Render(CellFlags.Faint);
		Assert.True(Darkness(normal) > 0);
		Assert.False(normal.SequenceEqual(heavy));
		Assert.False(normal.SequenceEqual(slanted));
		Assert.False(heavy.SequenceEqual(heavySlanted));
		Assert.False(slanted.SequenceEqual(heavySlanted));
		Assert.InRange(Darkness(faint), Darkness(normal) * 0.35, Darkness(normal) * 0.65);
	}
}
