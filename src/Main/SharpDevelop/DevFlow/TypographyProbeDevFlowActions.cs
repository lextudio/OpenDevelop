// TEMPORARY Phase 1 application-level probe for the OpenMono typography work.
// It answers the questions the in-process unit probe cannot: does the real IDE's
// ProGPU text provider accept a folder-based FontFamily in AvalonEdit, does the
// Display-mode override hold, and does the terminal's Nerd family resolve?
// Invoke it with: POST /api/v1/invoke/actions/od.font-probe
// Delete this file once doc/technotes/typography.md and the font service land.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using ProGPU.Wpf.Interop;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class TypographyProbeDevFlowActions
	{
		[DevFlowAction("od.font-probe", Description = "TEMPORARY Phase 1 typography probe: resolve OpenMono from a private folder, run it through AvalonEdit and the terminal's FormattedText path, and report the effective text mode. Pass the fonts root when it is not artifacts/font-probe/fonts.")]
		public static string Probe(string fontsRoot = "")
		{
			var report = new List<string>();
			string root = string.IsNullOrWhiteSpace(fontsRoot) ? FindFontsRoot() : Path.GetFullPath(fontsRoot);
			report.Add("fonts root: " + (root ?? "(not found)"));
			if (root == null)
				return JsonSerializer.Serialize(new { success = false, report });

			try {
				ProbeCore(root, report);
			} catch (Exception ex) {
				report.Add("probe failed: " + ex);
				return JsonSerializer.Serialize(new { success = false, report });
			}
			return JsonSerializer.Serialize(new { success = true, report });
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

		static void ProbeCore(string root, List<string> report)
		{
			var editorDir = Path.Combine(root, "OpenMono");
			var nerdDir = Path.Combine(root, "OpenMonoNerd");
			var editorUri = new Uri(editorDir + Path.DirectorySeparatorChar, UriKind.Absolute);
			var nerdUri = new Uri(nerdDir + Path.DirectorySeparatorChar, UriKind.Absolute);

			var editorFamilies = Fonts.GetFontFamilies(editorUri);
			var openMono = editorFamilies.FirstOrDefault(f => Names(f).Any(n => n.Contains("OpenMono", StringComparison.OrdinalIgnoreCase)));
			report.Add("folder families: " + string.Join(", ", editorFamilies.Select(f => string.Join("/", Names(f)) + "(" + Sources(f) + ")")));
			report.Add("OpenMono resolved: " + (openMono != null));
			report.Add("system families contain OpenMono: " + Fonts.SystemFontFamilies.Any(f => Names(f).Any(n => n.Contains("OpenMono", StringComparison.OrdinalIgnoreCase))));
			report.Add("system families contain OpenMono Nerd: " + Fonts.SystemFontFamilies.Any(f => Names(f).Any(n => n.Replace(" ", "").Contains("OpenMonoNerd", StringComparison.OrdinalIgnoreCase))));
			report.Add("FontService default editor: " + ICSharpCode.SharpDevelop.FontService.DefaultCodeEditorFamily
				+ ", OpenMono available: " + ICSharpCode.SharpDevelop.FontService.IsFamilyAvailable("OpenMono"));
			var codeOptionsType = Type.GetType("ICSharpCode.AvalonEdit.AddIn.Options.CodeEditorOptions, ICSharpCode.AvalonEdit.AddIn");
			var codeOptions = codeOptionsType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
			var codeFontFamily = codeOptions?.GetType().GetProperty("FontFamily")?.GetValue(codeOptions);
			report.Add("CodeEditorOptions.FontFamily: " + (codeFontFamily ?? "(unavailable)"));

			var byName = new FontFamily("OpenMono");
			report.Add("name-only FontFamily typefaces: " + Count(byName) + ", glyph sources: " + Sources(byName));

			report.Add("provider registered: " + PortableWpfServiceRegistry.TryGetTextFormatting(out var formatter)
				+ ", implements Display: " + (formatter is IPortableDisplayTextFormatting));

			if (openMono == null) {
				report.Add("no OpenMono family; stopping the editor probe");
				return;
			}

			// AvalonEdit, the real editor stack.
			ProbeEditor(openMono, "OpenMono", report);
			ProbeEditor(new FontFamily("Menlo"), "Menlo(control)", report);
			ProbeLigatures(openMono, report);
			ProbeCjkShape(openMono, report);

			// The terminal draws with FormattedText and a Typeface; it cannot take a BaseUri yet.
			var nerdFamilies = Fonts.GetFontFamilies(nerdUri);
			var nerd = nerdFamilies.FirstOrDefault(f => Names(f).Any(n => n.Replace(" ", "").Contains("OpenMonoNerd", StringComparison.OrdinalIgnoreCase)));
			report.Add("Nerd resolved: " + (nerd != null) + " as " + (nerd == null ? "(none)" : string.Join("/", Names(nerd))));
			if (nerd != null) {
				var regular = new Typeface(nerd, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
				var bold = new Typeface(nerd, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
				double m = Measure(regular, "M", 13, 1.0), icon = Measure(regular, "\uE700", 13, 1.0), cjk = Measure(regular, "中", 13, 1.0);
				report.Add("Nerd FormattedText: M=" + F(m) + " icon(E700)=" + F(icon) + " 中文 cell=" + F(cjk) + " bold M=" + F(Measure(bold, "M", 13, 1.0)));
				report.Add("Nerd by name-only glyphs: " + Sources(new FontFamily("OpenMono Nerd")));
			}

			// The app's Display-mode guard is the interesting part: report the effective mode.
			report.Add("TextFormattingMode override: " + TextOptions.GetTextFormattingMode(new TextBlock()));
			foreach (var mode in new[] { TextFormattingMode.Ideal, TextFormattingMode.Display }) {
				try {
					var block = new TextBlock { Text = "中文注释 =>", FontFamily = openMono, FontSize = 13 };
					TextOptions.SetTextFormattingMode(block, mode);
					block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
					report.Add("TextBlock " + mode + ": " + F(block.DesiredSize.Width) + " x " + F(block.DesiredSize.Height));
				} catch (Exception ex) {
					report.Add("TextBlock " + mode + " threw: " + ex.GetType().Name + ": " + ex.Message);
				}
			}
		}

		readonly struct RenderedText
		{
			public RenderedText(byte[] pixels, int width, int height) { Pixels = pixels; Width = width; Height = height; }
			public byte[] Pixels { get; }
			public int Width { get; }
			public int Height { get; }
		}

		static void ProbeCjkShape(FontFamily family, List<string> report)
		{
			try {
				var openMono = RenderText(family, "中", 64);
				var notdef = RenderText(family, "\U0010FFFF", 64);
				report.Add("CJK shape: ink(中)=" + CountInk(openMono.Pixels)
					+ " centerInk=" + CenterInk(openMono)
					+ ", ink(notdef)=" + CountInk(notdef.Pixels)
					+ " centerInk=" + CenterInk(notdef)
					+ ", 中!=notdef " + !PixelsEqual(openMono.Pixels, notdef.Pixels));
				foreach (string candidate in new[] { "PingFang SC", "Hiragino Sans GB", "Songti SC", "STHeiti", "Arial Unicode MS", "Menlo" }) {
					var other = RenderText(new FontFamily(candidate), "中", 64);
					report.Add("  " + candidate + ": ink=" + CountInk(other.Pixels) + ", same=" + PixelsEqual(openMono.Pixels, other.Pixels));
				}
			} catch (Exception ex) {
				report.Add("CJK shape probe threw: " + ex.GetType().Name + ": " + ex.Message);
			}
		}

		static int CenterInk(RenderedText text)
		{
			// The center of a .notdef box is empty; a real Han glyph such as 中 crosses it.
			int minX = text.Width, minY = text.Height, maxX = -1, maxY = -1;
			for (int y = 0; y < text.Height; y++) {
				for (int x = 0; x < text.Width; x++) {
					if (!IsInk(text.Pixels, (y * text.Width + x) * 4)) continue;
					if (x < minX) minX = x;
					if (x > maxX) maxX = x;
					if (y < minY) minY = y;
					if (y > maxY) maxY = y;
				}
			}
			if (maxX < minX || maxY < minY) return 0;
			int left = minX + (maxX - minX) * 35 / 100, right = minX + (maxX - minX) * 65 / 100;
			int top = minY + (maxY - minY) * 35 / 100, bottom = minY + (maxY - minY) * 65 / 100;
			int ink = 0;
			for (int y = top; y <= bottom; y++) {
				for (int x = left; x <= right; x++) {
					if (IsInk(text.Pixels, (y * text.Width + x) * 4)) ink++;
				}
			}
			return ink;
		}

		static bool IsInk(byte[] pixels, int offset)
			=> pixels[offset] < 200 || pixels[offset + 1] < 200 || pixels[offset + 2] < 200;

		static RenderedText RenderText(FontFamily family, string text, double size)
		{
			var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
			var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, 1.0);
			int width = (int)Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 8;
			int height = (int)Math.Ceiling(formatted.Height) + 8;
			var visual = new DrawingVisual();
			using (DrawingContext dc = visual.RenderOpen()) {
				dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
				dc.DrawText(formatted, new Point(4, 4));
			}
			var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(visual);
			var pixels = new byte[width * height * 4];
			bitmap.CopyPixels(pixels, width * 4, 0);
			return new RenderedText(pixels, width, height);
		}

		static void ProbeLigatures(FontFamily family, List<string> report)
		{
			var optionsType = Type.GetType("ICSharpCode.AvalonEdit.AddIn.Options.CodeEditorOptions, ICSharpCode.AvalonEdit.AddIn");
			var transformerType = Type.GetType("ICSharpCode.AvalonEdit.AddIn.FontLigatureTransformer, ICSharpCode.AvalonEdit.AddIn");
			var options = optionsType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
			var ligaturesProperty = optionsType?.GetProperty("EnableFontLigatures");
			if (options == null || transformerType == null || ligaturesProperty == null) {
				report.Add("ligature probe: options/transformer unavailable");
				return;
			}

			bool original = (bool)(ligaturesProperty.GetValue(options) ?? false);
			try {
				byte[] off = RenderLigatureSample(family, transformerType, options, ligaturesProperty, false);
				byte[] on = RenderLigatureSample(family, transformerType, options, ligaturesProperty, true);
				report.Add("ligature probe: off ink=" + CountInk(off) + ", on ink=" + CountInk(on)
					+ ", pixels identical=" + PixelsEqual(off, on));
			} catch (Exception ex) {
				report.Add("ligature probe threw: " + ex.GetType().Name + ": " + ex.Message);
			} finally {
				try { ligaturesProperty.SetValue(options, original); } catch { }
			}
		}

		static byte[] RenderLigatureSample(FontFamily family, Type transformerType, object options, PropertyInfo ligaturesProperty, bool ligatures)
		{
			ligaturesProperty.SetValue(options, ligatures);
			var transformer = Activator.CreateInstance(transformerType, options);
			var editor = new TextEditor {
				FontFamily = family,
				FontSize = 32,
				Text = "=> !== ::",
				Background = Brushes.White,
				Foreground = Brushes.Black,
				ShowLineNumbers = false,
			};
			editor.TextArea.TextView.LineTransformers.Add((IVisualLineTransformer)transformer);
			var window = new Window {
				Content = editor,
				WindowStyle = WindowStyle.None,
				ShowInTaskbar = false,
				ShowActivated = false,
				ResizeMode = ResizeMode.NoResize,
				Width = 480,
				Height = 140,
				Left = 0,
				Top = 0,
				Opacity = 0,
			};
			try {
				window.Show();
				window.UpdateLayout();
				editor.TextArea.TextView.EnsureVisualLines();
				int width = (int)Math.Max(1, Math.Ceiling(editor.ActualWidth));
				int height = (int)Math.Max(1, Math.Ceiling(editor.ActualHeight));
				var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
				bitmap.Render(editor);
				var pixels = new byte[width * height * 4];
				bitmap.CopyPixels(pixels, width * 4, 0);
				return pixels;
			} finally {
				window.Close();
			}
		}

		static int CountInk(byte[] pixels)
		{
			int ink = 0;
			for (int i = 0; i < pixels.Length; i += 4) {
				if (pixels[i] < 200 || pixels[i + 1] < 200 || pixels[i + 2] < 200)
					ink++;
			}
			return ink;
		}

		static bool PixelsEqual(byte[] left, byte[] right)
		{
			if (left.Length != right.Length)
				return false;
			for (int i = 0; i < left.Length; i++) {
				if (left[i] != right[i])
					return false;
			}
			return true;
		}

		static void ProbeEditor(FontFamily family, string label, List<string> report)
		{
			Window? window = null;
			try {
				const string text = "int x = 1; // 中文注释 => !==\nsecond line";
				var editor = new TextEditor {
					FontFamily = family,
					FontSize = 13,
					Text = text,
					Background = Brushes.White,
					Foreground = Brushes.Black,
					ShowLineNumbers = true,
				};
				window = new Window {
					Content = editor,
					WindowStyle = WindowStyle.None,
					ShowInTaskbar = false,
					ShowActivated = false,
					ResizeMode = ResizeMode.NoResize,
					Width = 640,
					Height = 200,
					Left = 0,
					Top = 0,
					Opacity = 0,
				};
				window.Show();
				window.UpdateLayout();
				editor.TextArea.TextView.EnsureVisualLines();
				report.Add(label + " visual lines: " + editor.TextArea.TextView.VisualLines.Count
					+ " lengths=[" + string.Join(",", editor.TextArea.TextView.VisualLines.Select(v => v.VisualLength)) + "]"
					+ " effective mode=" + TextOptions.GetTextFormattingMode(editor));
				var position = editor.TextArea.TextView.GetPosition(new Point(7.8 * 5 + 2, 5));
				report.Add(label + " caret hit at x=5 cells: " + (position.HasValue ? "line " + position.Value.Line + " col " + position.Value.Column : "(none)"));
				report.Add(label + " ink pixels: " + InkPixels(editor) + " of " + (int)Math.Max(1, editor.ActualWidth) + "x" + (int)Math.Max(1, editor.ActualHeight));
			} catch (Exception ex) {
				report.Add(label + " editor threw: " + ex.GetType().Name + ": " + ex.Message);
			} finally {
				window?.Close();
			}
		}

		static int InkPixels(FrameworkElement element)
		{
			var width = (int)Math.Max(1, Math.Ceiling(element.ActualWidth));
			var height = (int)Math.Max(1, Math.Ceiling(element.ActualHeight));
			var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(element);
			var stride = width * 4;
			var pixels = new byte[stride * height];
			bitmap.CopyPixels(pixels, stride, 0);
			int ink = 0;
			for (int i = 0; i < pixels.Length; i += 4) {
				if (pixels[i] < 200 || pixels[i + 1] < 200 || pixels[i + 2] < 200)
					ink++;
			}
			return ink;
		}

		static IEnumerable<string> Names(FontFamily family)
		{
			try {
				return family.FamilyNames.Values.ToArray();
			} catch {
				return Array.Empty<string>();
			}
		}

		static int Count(FontFamily family)
		{
			try {
				return family.GetTypefaces().Count();
			} catch {
				return -1;
			}
		}

		static string Sources(FontFamily family)
		{
			try {
				var sources = family.GetTypefaces()
					.Select(t => t.TryGetGlyphTypeface(out var g) ? Path.GetFileName(g.FontUri.LocalPath) : null)
					.Where(s => s != null)
					.ToArray();
				return sources.Length == 0 ? "(none)" : string.Join(",", sources);
			} catch (Exception ex) {
				return ex.GetType().Name;
			}
		}

		static double Measure(Typeface typeface, string text, double size, double pixelsPerDip)
			=> new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, pixelsPerDip).WidthIncludingTrailingWhitespace;

		static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
	}
}
