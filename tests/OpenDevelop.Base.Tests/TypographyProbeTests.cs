// TEMPORARY Phase 1 probe for the OpenMono typography work (see doc/technotes/typography.md
// once it exists). It is not a maintained test: it only runs when the OpenMono files are present
// under artifacts/font-probe/fonts (or OD_FONT_PROBE_DIR), and writes its full report to
// artifacts/font-probe/report.md so a passing run still leaves evidence. Delete this file (and the
// probe action in the shell) once the font infrastructure is in place.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class TypographyProbeTests
{
	readonly ITestOutputHelper output;

	public TypographyProbeTests(ITestOutputHelper output)
	{
		this.output = output;
	}

	static string? FindRepoRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory != null) {
			if (Directory.Exists(Path.Combine(directory.FullName, "data", "fonts"))
				|| Directory.Exists(Path.Combine(directory.FullName, "artifacts", "font-probe")))
				return directory.FullName;
			directory = directory.Parent;
		}
		return null;
	}

	static string? FindFontsRoot()
	{
		var configured = Environment.GetEnvironmentVariable("OD_FONT_PROBE_DIR");
		if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
			return Path.GetFullPath(configured);

		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory != null) {
			var shipped = Path.Combine(directory.FullName, "data", "fonts");
			if (Directory.Exists(Path.Combine(shipped, "OpenMono")))
				return shipped;
			var probe = Path.Combine(directory.FullName, "artifacts", "font-probe", "fonts");
			if (Directory.Exists(Path.Combine(probe, "OpenMono")))
				return probe;
			directory = directory.Parent;
		}
		return null;
	}

	[UIFact]
	public void OpenMono_loads_from_a_private_folder()
	{
		var fontsRoot = FindFontsRoot();
		if (fontsRoot == null)
			Assert.Skip("OpenMono probe fonts are not present under artifacts/font-probe/fonts.");

		var openMonoDir = Path.Combine(fontsRoot!, "OpenMono");
		var nerdDir = Path.Combine(fontsRoot!, "OpenMonoNerd");
		var expectedFiles = new (string File, FontStyle Style, FontWeight Weight)[] {
			("OpenMono-Regular.ttf", FontStyles.Normal, FontWeights.Normal),
			("OpenMono-Bold.ttf", FontStyles.Normal, FontWeights.Bold),
			("OpenMono-Italic.ttf", FontStyles.Italic, FontWeights.Normal),
			("OpenMono-BoldItalic.ttf", FontStyles.Italic, FontWeights.Bold),
		};
		foreach (var entry in expectedFiles)
			Assert.True(File.Exists(Path.Combine(openMonoDir, entry.File)), "Missing probe font " + entry.File);

		var report = new StringBuilder();
		report.AppendLine("# OpenMono Phase 1 probe");
		report.AppendLine();
		report.AppendLine("- Platform: " + Environment.OSVersion);
		report.AppendLine("- Runtime: " + Environment.Version);
		report.AppendLine("- Fonts root: `" + fontsRoot + "`");
		report.AppendLine("- AppContext.BaseDirectory: `" + AppContext.BaseDirectory + "`");
		report.AppendLine();

		// 1. Is the family visible without a base URI (the current default-font path)?
		var byName = new FontFamily("OpenMono");
		report.AppendLine("## System lookup");
		report.AppendLine();
		report.AppendLine("- `Fonts.SystemFontFamilies` contains OpenMono: " + Contains(fontsRoot!, "OpenMono"));
		report.AppendLine("- `new FontFamily(\"OpenMono\")` typefaces: " + SafeTypefaceCount(byName));
		report.AppendLine("- `new FontFamily(\"OpenMono\")` glyph source: " + DescribeSources(byName));
		report.AppendLine();

		// 2. Folder enumeration, the documented private-font API.
		var folderUri = new Uri(openMonoDir + Path.DirectorySeparatorChar, UriKind.Absolute);
		ICollection<FontFamily> families = Array.Empty<FontFamily>();
		string loadError = "";
		try {
			families = Fonts.GetFontFamilies(folderUri);
		} catch (Exception ex) {
			loadError = ex.GetType().Name + ": " + ex.Message;
		}
		report.AppendLine("## `Fonts.GetFontFamilies(Uri)`");
		report.AppendLine();
		report.AppendLine("- Folder URI: `" + folderUri + "`");
		report.AppendLine("- Load error: " + (loadError.Length == 0 ? "(none)" : loadError));
		report.AppendLine("- Families: " + families.Count);
		foreach (var family in families) {
			report.AppendLine("  - Source=`" + SafeSource(family) + "` BaseUri=`" + (family.BaseUri?.ToString() ?? "(null)") + "` names=[" + string.Join(", ", SafeNames(family)) + "] typefaces=" + SafeTypefaceCount(family));
		}
		report.AppendLine();

		var openMono = families.FirstOrDefault(family =>
			SafeNames(family).Any(name => name.Contains("OpenMono", StringComparison.OrdinalIgnoreCase)) ||
			SafeSource(family).Contains("OpenMono", StringComparison.OrdinalIgnoreCase));

		report.AppendLine("## Typeface selection (what AvalonEdit/ILSpy ask for)");
		report.AppendLine();
		if (openMono != null) {
			foreach (var entry in expectedFiles) {
				var typeface = new Typeface(openMono, entry.Style, entry.Weight, FontStretches.Normal);
				var selected = typeface.TryGetGlyphTypeface(out var glyphs) ? Path.GetFileName(glyphs.FontUri.LocalPath) : "(no glyph typeface)";
				report.AppendLine("- " + entry.Style + "/" + entry.Weight + " -> `" + selected + "`");
			}
		}
		report.AppendLine();

		report.AppendLine("## Base-URI family reference");
		report.AppendLine();
		foreach (var reference in new[] { "./#OpenMono", "./OpenMono-Regular.ttf#OpenMono" }) {
			try {
				var family = new FontFamily(folderUri, reference);
				report.AppendLine("- `" + reference + "` -> typefaces=" + SafeTypefaceCount(family) + ", sources=" + DescribeSources(family));
			} catch (Exception ex) {
				report.AppendLine("- `" + reference + "` -> " + ex.GetType().Name + ": " + ex.Message);
			}
		}
		report.AppendLine();

		// 3. Per-style glyph resolution, and proof that it is OpenMono and not a fallback.
		report.AppendLine("## Style resolution");
		report.AppendLine();
		if (openMono != null) {
			foreach (var entry in expectedFiles) {
				var expectedPath = Path.Combine(openMonoDir, entry.File);
				var match = FindTypeface(openMono, expectedPath, out var glyphs);
				report.AppendLine("- `" + entry.File + "`: " + (match == null ? "NOT FOUND" : "found"));
				if (glyphs != null) {
					report.AppendLine("  - FontUri=`" + glyphs.FontUri.LocalPath + "`");
					report.AppendLine("  - FamilyNames=[" + string.Join(", ", glyphs.FamilyNames.Values) + "]");
					report.AppendLine("  - Style=" + glyphs.Style + " Weight=" + glyphs.Weight + " Stretch=" + glyphs.Stretch);
					report.AppendLine("  - AdvanceWidth[M]=" + Advance(glyphs, 'M') + " Baseline=" + glyphs.Baseline + " Height=" + glyphs.Height);
					report.AppendLine("  - Glyphs=" + glyphs.CharacterToGlyphMap.Count + " HasCJK(4E2D)=" + glyphs.CharacterToGlyphMap.ContainsKey(0x4E2D));
				}
			}
		}
		report.AppendLine();

		var nerdUri = new Uri(nerdDir + Path.DirectorySeparatorChar, UriKind.Absolute);
		ICollection<FontFamily> nerdFamilies = Array.Empty<FontFamily>();
		try {
			nerdFamilies = Fonts.GetFontFamilies(nerdUri);
		} catch (Exception ex) {
			report.AppendLine("- OpenMonoNerd load error: " + ex.GetType().Name + ": " + ex.Message);
		}
		report.AppendLine("## OpenMono Nerd");
		report.AppendLine();
		foreach (var family in nerdFamilies) {
			report.AppendLine("  - Source=`" + SafeSource(family) + "` names=[" + string.Join(", ", SafeNames(family)) + "] typefaces=" + SafeTypefaceCount(family) + " glyphs=" + DescribeSources(family));
		}
		var nerd = nerdFamilies.FirstOrDefault(family =>
			SafeNames(family).Any(name => name.Replace(" ", "").Contains("OpenMonoNerd", StringComparison.OrdinalIgnoreCase)) ||
			SafeSource(family).Contains("OpenMonoNerd", StringComparison.OrdinalIgnoreCase));
		report.AppendLine("- OpenMonoNerd families: " + nerdFamilies.Count + ", resolved=" + (nerd != null));
		if (nerd != null) {
			var glyphs = FindTypeface(nerd, Path.Combine(nerdDir, "OpenMonoNerd-Regular.ttf"), out var found) != null ? found : null;
			report.AppendLine("  - Regular FontUri=`" + (glyphs?.FontUri.LocalPath ?? "(none)") + "` Glyphs=" + (glyphs?.CharacterToGlyphMap.Count ?? 0));
			report.AppendLine("  - Icons present (U+E700): " + (glyphs != null && glyphs.CharacterToGlyphMap.ContainsKey(0xE700)));
			if (glyphs != null) {
				var unit = Advance(glyphs, 'M');
				report.AppendLine("  - Cell: M=" + F(unit) + ", U+E700=" + F(glyphs.CharacterToGlyphMap.TryGetValue(0xE700, out var iconIndex) && glyphs.AdvanceWidths.TryGetValue(iconIndex, out var iconWidth) ? iconWidth : 0));
			}
		}
		report.AppendLine();

		// 4. TextFormatter metrics, including the CJK fallback question.
		report.AppendLine("## FormattedText metrics (13 DIP)");
		report.AppendLine();
		var candidates = new List<(string Name, FontFamily Family)> { ("OpenMono", openMono ?? byName), ("Menlo", new FontFamily("Menlo")), ("PingFang SC", new FontFamily("PingFang SC")) };
		foreach (var candidate in candidates) {
			foreach (var ppd in new[] { 1.0, 2.0 }) {
				var m = Measure(candidate.Family, "M", ppd);
				var mmmm = Measure(candidate.Family, "MMMM", ppd);
				var iDot = Measure(candidate.Family, "i.", ppd);
				var mw = Measure(candidate.Family, "mw", ppd);
				var cjk = Measure(candidate.Family, "中", ppd);
				var cjk2 = Measure(candidate.Family, "中文", ppd);
				var arrow = Measure(candidate.Family, "=>", ppd);
				report.AppendLine("- " + candidate.Name + " @ppd=" + ppd.ToString(CultureInfo.InvariantCulture)
					+ ": M=" + F(m) + " MMMM=" + F(mmmm) + " (4xM=" + F(m * 4) + ")"
					+ " i.=" + F(iDot) + " mw=" + F(mw)
					+ " 中=" + F(cjk) + " 中文=" + F(cjk2)
					+ " =>" + F(arrow));
			}
		}
		report.AppendLine();
		if (openMono != null) {
			report.AppendLine("### calt sequences (cells must be preserved)");
			report.AppendLine();
			foreach (var sequence in new[] { "=>", "->", "===", "!==", "<=>", "||", ":::", "/*", "*/" }) {
				var expected = sequence.Length * Measure(openMono, "M", 1.0);
				var actual = Measure(openMono, sequence, 1.0);
				report.AppendLine("- `" + sequence + "` = " + F(actual) + " (" + sequence.Length + " cells = " + F(expected) + ") " + (Math.Abs(actual - expected) < 0.01 ? "OK" : "MISMATCH"));
			}
			report.AppendLine();
			var cjkOpenMono = Measure(openMono, "中", 1.0);
			var cjkPingFang = Measure(new FontFamily("PingFang SC"), "中", 1.0);
			report.AppendLine("- OpenMono lacks U+4E2D; FormattedText width '中' is " + F(cjkOpenMono) + ", PingFang SC is " + F(cjkPingFang)
				+ " -> " + (Math.Abs(cjkOpenMono - cjkPingFang) < 0.01
					? "advance matches a CJK fallback family (shape still needs a visual check; a tofu box also has this advance)"
					: "advance differs from PingFang SC (either another fallback family or a missing glyph)"));
		}
		report.AppendLine();

		// 5. A TextBlock layout in both formatting modes is the cheapest check that the
		//    portable Display/Ideal paths accept the resolved family (and CJK).
		report.AppendLine("## TextBlock layout");
		report.AppendLine();
		foreach (var mode in new[] { TextFormattingMode.Ideal, TextFormattingMode.Display }) {
			foreach (var text in new[] { "int x = 1;", "中文注释" }) {
				try {
					var block = new TextBlock { Text = text, FontFamily = openMono ?? byName, FontSize = 13 };
					TextOptions.SetTextFormattingMode(block, mode);
					block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
					report.AppendLine("- " + mode + " `" + text + "` -> " + F(block.DesiredSize.Width) + " x " + F(block.DesiredSize.Height));
				} catch (Exception ex) {
					report.AppendLine("- " + mode + " `" + text + "` -> " + ex.GetType().Name + ": " + ex.Message);
				}
			}
		}
		report.AppendLine();

		var reportPath = Path.Combine(FindRepoRoot() ?? AppContext.BaseDirectory, "artifacts", "font-probe", "report.md");
		Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
		File.WriteAllText(reportPath, report.ToString());
		output.WriteLine(report.ToString());

		// Core facts, so a failure names the missing capability.
		Assert.True(loadError.Length == 0, "Fonts.GetFontFamilies failed: " + loadError);
		Assert.True(families.Count > 0, "Fonts.GetFontFamilies returned no families.");
		Assert.NotNull(openMono);
		foreach (var entry in expectedFiles) {
			Assert.NotNull(FindTypeface(openMono!, Path.Combine(openMonoDir, entry.File), out _));
		}
		var fourM = Measure(openMono!, "MMMM", 1.0);
		var oneM = Measure(openMono!, "M", 1.0);
		Assert.True(Math.Abs(fourM - oneM * 4) < 0.01, "OpenMono is not monospaced by FormattedText: 4xM=" + fourM + " MMMM=" + oneM * 4);
	}

	static bool Contains(string root, string name)
	{
		try {
			return Fonts.SystemFontFamilies.Any(family => SafeNames(family).Any(n => n.Contains(name, StringComparison.OrdinalIgnoreCase)));
		} catch {
			return false;
		}
	}

	static int SafeTypefaceCount(FontFamily family)
	{
		try {
			return family.GetTypefaces().Count();
		} catch (Exception ex) {
			return -1;
		}
	}

	static string DescribeSources(FontFamily family)
	{
		try {
			var sources = new List<string>();
			foreach (var typeface in family.GetTypefaces()) {
				if (typeface.TryGetGlyphTypeface(out var glyphs))
					sources.Add(Path.GetFileName(glyphs.FontUri.LocalPath));
			}
			return sources.Count == 0 ? "(none)" : string.Join(", ", sources);
		} catch (Exception ex) {
			return ex.GetType().Name + ": " + ex.Message;
		}
	}

	static Typeface? FindTypeface(FontFamily family, string expectedPath, out GlyphTypeface? glyphs)
	{
		glyphs = null;
		try {
			var expected = Path.GetFullPath(expectedPath);
			foreach (var typeface in family.GetTypefaces()) {
				if (!typeface.TryGetGlyphTypeface(out var candidate))
					continue;
				if (string.Equals(Path.GetFullPath(candidate.FontUri.LocalPath), expected, StringComparison.OrdinalIgnoreCase)) {
					glyphs = candidate;
					return typeface;
				}
			}
		} catch {
		}
		return null;
	}

	static double Advance(GlyphTypeface glyphs, char ch)
		=> glyphs.CharacterToGlyphMap.TryGetValue(ch, out var glyphsIndex) && glyphs.AdvanceWidths.TryGetValue(glyphsIndex, out var width) ? width : 0;

	static string SafeSource(FontFamily family)
	{
		try {
			return family.Source ?? "";
		} catch {
			return "";
		}
	}

	static IEnumerable<string> SafeNames(FontFamily family)
	{
		try {
			return family.FamilyNames.Values.ToArray();
		} catch {
			return Array.Empty<string>();
		}
	}

	static double Measure(FontFamily family, string text, double pixelsPerDip)
	{
		var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
		return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 13, Brushes.Black, pixelsPerDip).WidthIncludingTrailingWhitespace;
	}

	static string F(double value)
		=> value.ToString("0.###", CultureInfo.InvariantCulture);
}
