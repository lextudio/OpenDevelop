using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("20 General workbench fixture")]
public sealed class TextMateGrammarIntegrationTests
{
    readonly OpenDevelopAppFixture _app;
    public TextMateGrammarIntegrationTests(OpenDevelopAppFixture app) => _app = app;

    // The highlighter is installed shortly after the document opens; poll instead of reading once.
    async Task<JsonElement> WaitForTextMateAsync()
    {
        JsonElement state = default;
        for (int i = 0; i < 40; i++) {
            state = await _app.InvokeAsync("od.active-editor.textmate");
            if (state.GetProperty("usesTextMate").GetBoolean()) break;
            await Task.Delay(250);
        }
        return state;
    }

    [Fact]
    public async Task AddInRegisteredTextMateGrammar_InstallsForItsDeclaredExtension()
    {
        var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".odtm");
        await File.WriteAllTextAsync(file, "widget \"value\"");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
            var state = await WaitForTextMateAsync();
            Assert.True(state.GetProperty("active").GetBoolean(), state.ToString());
            Assert.True(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());
			Assert.Contains(state.GetProperty("tokens").EnumerateArray(), token =>
				token.GetProperty("text").GetString() == "widget" && !string.IsNullOrEmpty(token.GetProperty("foreground").GetString()));
        }
        finally { File.Delete(file); }
    }

	// Languages that used to be colored by an XSHD mode only: the AddIn now registers a built-in grammar for each.
	[Theory]
	[InlineData(".cs", "class")]
	[InlineData(".ts", "const")]
	[InlineData(".js", "const")]
	[InlineData(".css", "color")]
	[InlineData(".fs", "let")]
	[InlineData(".html", "div")]
	[InlineData(".xml", "root")]
	[InlineData(".xaml", "Grid")]
	[InlineData(".po", "msgid")]
	[InlineData(".blp", "using")]
	[InlineData(".il", ".class")]
	public async Task FormerXshdLanguages_UseTextMateWithColouredTokens(string extension, string token)
	{
		string text = extension switch {
			".cs" => "class C { }",
			".ts" or ".js" => "const x = 1;",
			".css" => "p { color: red; }",
			".fs" => "let x = 1",
			".html" => "<div></div>",
			".xaml" => "<Grid></Grid>",
			".po" => "msgid \"hello\"\nmsgstr \"\"",
			".blp" => "using Gtk 4.0;\n\ntemplate $App : Gtk.Window { }",
			".il" => ".class public auto ansi beforefieldinit C\n{\n  IL_0000: ldarg.0\n  ret\n}",
			_ => "<root></root>"
		};
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + extension);
		await File.WriteAllTextAsync(file, text);
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			// The previously active editor can still be reported right after open-file, so wait for this
			// document's own coloured token instead of the first TextMate state.
			JsonElement state = default;
			bool coloured = false;
			for (int i = 0; i < 40 && !coloured; i++) {
				state = await _app.InvokeAsync("od.active-editor.textmate");
				coloured = state.GetProperty("usesTextMate").GetBoolean() && state.GetProperty("tokens").EnumerateArray().Any(t =>
					(t.GetProperty("text").GetString() ?? "").Trim() == token && !string.IsNullOrEmpty(t.GetProperty("foreground").GetString()));
				if (!coloured) await Task.Delay(250);
			}
			Assert.True(coloured, extension + ": " + state);
		}
		finally { File.Delete(file); }
	}

	// The editor's language identity is the TextMate language id its extension is registered for; it no longer
	// comes from an XSHD definition's name. The TextContent condition and other consumers read it.
	[Theory]
	[InlineData(".xml", "xml")]
	[InlineData(".cs", "csharp")]
	[InlineData(".tt", "t4")]
	[InlineData(".razor", "razor")]
	[InlineData(".il", "il")]
	[InlineData(".po", "po")]
	[InlineData(".unregistered", null)]
	public async Task EditorLanguageId_FollowsTheTextMateRegistration(string extension, string expected)
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + extension);
		await File.WriteAllTextAsync(file, "x");
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var state = await _app.InvokeAsync("od.active-editor.textmate");
			Assert.True(state.GetProperty("active").GetBoolean(), state.ToString());
			var languageId = state.GetProperty("languageId");
			if (expected == null)
				Assert.Equal(JsonValueKind.Null, languageId.ValueKind);
			else
				Assert.Equal(expected, languageId.GetString());
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public async Task UnregisteredExtension_FallsBackWithoutTextMate()
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".unregistered");
		await File.WriteAllTextAsync(file, "widget");
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var state = await _app.InvokeAsync("od.active-editor.textmate");
			Assert.True(state.GetProperty("active").GetBoolean(), state.ToString());
			Assert.False(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public async Task MalformedGrammarPackage_FallsBackWithoutTextMate()
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".odtmbad");
		await File.WriteAllTextAsync(file, "widget");
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var state = await _app.InvokeAsync("od.active-editor.textmate");
			Assert.True(state.GetProperty("active").GetBoolean(), state.ToString());
			Assert.False(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public async Task MultiLineString_RetainsStateOnLaterLine()
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".odtm");
		await File.WriteAllTextAsync(file, "\"open\nwidget\n\"\nwidget");
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			await WaitForTextMateAsync();
			var inString = await _app.InvokeAsync("od.active-editor.textmate", 2);
			var tokens2 = inString.GetProperty("tokens").EnumerateArray().ToArray();
			// Line 2 is inside the string, so it must be colored like the string, not as a keyword.
			var after = await _app.InvokeAsync("od.active-editor.textmate", 4);
			var keywordColor = after.GetProperty("tokens").EnumerateArray().First(t => t.GetProperty("text").GetString() == "widget").GetProperty("foreground").GetString();
			var line2Color = tokens2.First(t => t.GetProperty("text").GetString() == "widget").GetProperty("foreground").GetString();
			Assert.NotEqual(keywordColor, line2Color);
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public async Task TokenizationFailure_DropsColorizerWithoutBreakingEditor()
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".odtm");
		await File.WriteAllTextAsync(file, "widget \"value\"");
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var installed = await WaitForTextMateAsync();
			Assert.True(installed.GetProperty("usesTextMate").GetBoolean(), installed.ToString());
			var failed = await _app.InvokeAsync("od.active-editor.textmate-fail");
			Assert.True(failed.GetProperty("hadColorizer").GetBoolean(), failed.ToString());
			JsonElement state = default;
			for (int i = 0; i < 20; i++) {
				state = await _app.InvokeAsync("od.active-editor.textmate");
				if (!state.GetProperty("usesTextMate").GetBoolean()) break;
				await Task.Delay(250);
			}
			Assert.True(state.GetProperty("active").GetBoolean(), state.ToString());
			Assert.False(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public async Task TokenizationFailure_RestoresXshdHighlighting()
	{
		// .patch has a built-in XSHD definition and is claimed by a test-mode TextMate fixture.
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".patch");
		await File.WriteAllTextAsync(file, "widget \"value\"");
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var before = await WaitForTextMateAsync();
			Assert.True(before.GetProperty("usesTextMate").GetBoolean(), before.ToString());
			Assert.False(before.GetProperty("usesXshd").GetBoolean(), before.ToString());
			Assert.True((await _app.InvokeAsync("od.active-editor.textmate-fail")).GetProperty("hadColorizer").GetBoolean());
			JsonElement state = default;
			for (int i = 0; i < 20; i++) {
				state = await _app.InvokeAsync("od.active-editor.textmate");
				if (state.GetProperty("usesXshd").GetBoolean()) break;
				await Task.Delay(250);
			}
			Assert.False(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());
			Assert.True(state.GetProperty("usesXshd").GetBoolean(), state.ToString());
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public async Task LargeFile_TokenizesIncrementallyUntilTheRequestedLine()
	{
		// The per-render line cap (512) means a late line is reached over several passes.
		const int lastLine = 5000;
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".odtm");
		await File.WriteAllTextAsync(file, string.Join("\n", Enumerable.Repeat("widget \"value\"", lastLine)));
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			await WaitForTextMateAsync();
			int tokens = 0;
			for (int i = 0; i < 200 && tokens == 0; i++) {
				var state = await _app.InvokeAsync("od.active-editor.textmate", lastLine);
				Assert.True(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());
				tokens = state.GetProperty("tokens").GetArrayLength();
				if (tokens == 0) await Task.Delay(100);
			}
			Assert.True(tokens > 0, "Line " + lastLine + " was never tokenized.");
		}
		finally { File.Delete(file); }
	}

	// Mixed-language files: the built-in razor grammar nests C# and CSS inside HTML, which the XSHD modes
	// only approximated. Each case reads tokens of lines that belong to a different embedded language.
	[Theory]
	[InlineData(".razor")]
	[InlineData(".cshtml")]
	public async Task RazorFiles_HighlightHtmlAndEmbeddedCSharpAndCssWithTextMate(string extension)
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + extension);
		await File.WriteAllTextAsync(file, string.Join("\n",
			"@page \"/counter\"",                    // 1 directive
			"<h1 class=\"title\">Counter</h1>",      // 2 html
			"<p>Count: @(currentCount + 1)</p>",     // 3 inline C# expression inside html
			"@code {",                                // 4
			"    private int currentCount = 0;",     // 5 C# member
			"}",                                      // 6
			"<style>p { color: red; }</style>"));     // 7 css
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var state = await WaitForTextMateAsync();
			Assert.True(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());

			async Task<(string Text, string Foreground)[]> LineAsync(int line)
			{
				for (int i = 0; i < 40; i++) {
					var s = await _app.InvokeAsync("od.active-editor.textmate", line);
					var tokens = s.GetProperty("tokens").EnumerateArray()
						.Select(t => (Text: t.GetProperty("text").GetString() ?? "", Foreground: t.GetProperty("foreground").GetString() ?? "")).ToArray();
					if (tokens.Length > 0) return tokens;
					await Task.Delay(250);
				}
				return Array.Empty<(string, string)>();
			}

			var html = await LineAsync(2);
			var expression = await LineAsync(3);
			var member = await LineAsync(5);
			var css = await LineAsync(7);
			string Describe(params (string Text, string Foreground)[][] lines) => string.Join(" | ", lines.Select(l => string.Join(",", l.Select(t => t.Text + "=" + t.Foreground))));
			string all = Describe(html, expression, member, css);

			string Color(IEnumerable<(string Text, string Foreground)> tokens, string text) =>
				tokens.FirstOrDefault(t => t.Text.Trim() == text).Foreground;
			Assert.False(string.IsNullOrEmpty(Color(html, "h1")), "HTML tag name is uncoloured: " + all);
			Assert.False(string.IsNullOrEmpty(Color(member, "int")), "C# keyword inside @code is uncoloured: " + all);
			Assert.False(string.IsNullOrEmpty(Color(css, "color")), "CSS property inside <style> is uncoloured: " + all);
			// The embedded C# expression is tokenized as C#, not as one opaque HTML text run.
			Assert.Contains(expression, t => t.Text.Contains("currentCount"));
			Assert.DoesNotContain(expression, t => t.Text.Contains("currentCount + 1"));
			// A C# keyword and an HTML tag name come from different grammars, so they must not share a scope colour by accident
			// of one flat mode: the member line has more than one distinct colour.
			Assert.True(member.Select(t => t.Foreground).Distinct().Count() > 1, all);
		}
		finally { File.Delete(file); }
	}

	// The T4 grammar embeds the template language in control blocks and, after the output directive, the output
	// language chosen by its extension. What matters is that BOTH halves of the template are coloured: the control blocks
	// by the template language and the surrounding output text by the output type, including types such as
	// .html that no language AddIn registers a T4SyntaxMode for.
	[Theory]
	[InlineData(".html", "<html>", "class")]
	[InlineData(".xml", "<html>", "id")]
	[InlineData(".cs", "namespace", "class")]
	public async Task T4Template_ColoursControlBlocksAndTheOutputLanguage(string outputExtension, string outputToken, string nestedToken)
	{
		string body = outputExtension == ".cs"
			? "namespace Generated\n"
			: "<html>\n";
		string nested = outputExtension == ".cs"
			? "  public class <#= item #>Service { }"
			: "  <p class=\"x\" id=\"y\"><#= item #></p>";
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".tt");
		await File.WriteAllTextAsync(file, string.Join("\n",
			"<#@ template language=\"C#\" #>",                       // 1
			"<#@ output extension=\"" + outputExtension + "\" #>",   // 2
			body.TrimEnd('\n'),                                        // 3 output text
			"<# foreach (var item in new[] { \"a\" }) { #>",          // 4 C# control block
			nested,                                                    // 5 output text around an expression block
			"<# } #>"));                                               // 6
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var state = await WaitForTextMateAsync();
			Assert.True(state.GetProperty("usesTextMate").GetBoolean(), state.ToString());

			async Task<(string Text, string Foreground)[]> RunsAsync(int line)
			{
				for (int i = 0; i < 40; i++) {
					var s = await _app.InvokeAsync("od.active-editor.textmate", line);
					var tokens = s.GetProperty("tokens").EnumerateArray()
						.Select(t => (Text: t.GetProperty("text").GetString() ?? "", Foreground: t.GetProperty("foreground").GetString() ?? "")).ToArray();
					if (tokens.Length > 0) return tokens;
					await Task.Delay(250);
				}
				return Array.Empty<(string, string)>();
			}
			bool Coloured((string Text, string Foreground)[] runs, string text) =>
				runs.Any(run => run.Text.Contains(text) && !string.IsNullOrEmpty(run.Foreground));

			var output = await RunsAsync(3);
			var control = await RunsAsync(4);
			var around = await RunsAsync(5);
			string all = string.Join(" | ", new[] { output, control, around }.Select(l => string.Join(",", l.Select(t => t.Text + "=" + t.Foreground))));
			Assert.True(Coloured(control, "foreach"), "C# in the control block is uncoloured: " + all);
			Assert.True(Coloured(output, outputToken.Trim('<', '>')), "Output text is uncoloured for " + outputExtension + ": " + all);
			Assert.True(Coloured(around, nestedToken), "Output text around <#= #> is uncoloured for " + outputExtension + ": " + all);
		}
		finally { File.Delete(file); }
	}

	const string RazorSample = "@code {\n    private int currentCount = 0;\n}\n";

	// The colour of the C# keyword "int" in line 2 of the Razor sample, once TextMate has tokenized it.
	static async Task<string> IntColourAsync(Func<string, int, Task<JsonElement>> invoke, string notEqualTo = null)
	{
		string colour = "";
		for (int i = 0; i < 60; i++) {
			var s = await invoke("od.active-editor.textmate", 2);
			colour = s.GetProperty("tokens").EnumerateArray()
				.Where(t => t.GetProperty("text").GetString()?.Trim() == "int")
				.Select(t => t.GetProperty("foreground").GetString() ?? "").FirstOrDefault() ?? "";
			if (colour.Length > 0 && colour != notEqualTo) break;
			await Task.Delay(250);
		}
		return colour;
	}

	[Fact]
	public async Task SyntaxThemeOptionsPage_PicksAThemeAndOpenEditorsRecolour()
	{
		var file = Path.Combine(Path.GetTempPath(), "opendevelop-textmate-" + Guid.NewGuid().ToString("N") + ".razor");
		await File.WriteAllTextAsync(file, RazorSample);
		try {
			var opened = await _app.InvokeAsync("od.open-file", file);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			await WaitForTextMateAsync();
			Task<JsonElement> Invoke(string action, int line) => _app.InvokeAsync(action, line);
			string baseline = await IntColourAsync(Invoke);
			Assert.NotEmpty(baseline);

			// The page lists the light and the dark built-ins separately, each with its default selected.
			var page = await _app.InvokeAsync("od.editor.syntax-theme-options");
			var light = page.GetProperty("lightItems").EnumerateArray().Select(e => e.GetString()).ToArray();
			var dark = page.GetProperty("darkItems").EnumerateArray().Select(e => e.GetString()).ToArray();
			Assert.Contains("LightPlus", light);
			Assert.Contains("SolarizedLight", light);
			Assert.Contains("DarkPlus", dark);
			Assert.Contains("Monokai", dark);
			Assert.DoesNotContain("DarkPlus", light);
			Assert.DoesNotContain("LightPlus", dark);
			Assert.Equal("LightPlus", page.GetProperty("before").GetProperty("light").GetString());
			Assert.Equal("DarkPlus", page.GetProperty("before").GetProperty("dark").GetString());

			try {
				// Choosing and saving a light theme recolours the already open editor.
				var picked = await _app.InvokeAsync("od.editor.syntax-theme-options", "SolarizedLight", "Monokai");
				Assert.Equal("SolarizedLight", picked.GetProperty("stored").GetProperty("light").GetString());
				Assert.Equal("Monokai", picked.GetProperty("stored").GetProperty("dark").GetString());
				string recoloured = await IntColourAsync(Invoke, baseline);
				Assert.NotEqual(baseline, recoloured);
			}
			finally { await _app.InvokeAsync("od.editor.syntax-theme-options", "LightPlus", "DarkPlus"); }
			Assert.Equal(baseline, await IntColourAsync(Invoke));
		}
		finally { File.Delete(file); }
	}

	[Theory]
	[InlineData("LightSyntaxTheme=\"NoSuchTheme\"")]   // unknown name
	[InlineData("LightSyntaxTheme=\"DarkPlus\"")]      // a dark theme stored for the light slot
	public async Task UnusableStoredSyntaxTheme_FallsBackToTheDefaultColours(string attributes)
	{
		string work = Path.Combine(Path.GetTempPath(), "opendevelop-syntax-theme-" + Guid.NewGuid().ToString("N"));
		string configDir = Path.Combine(work, "config");
		Directory.CreateDirectory(configDir);
		await File.WriteAllTextAsync(Path.Combine(configDir, "OpenDevelopProperties.xml"),
			"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n  <SerializedObject key=\"CodeEditorOptions\">\n" +
			$"    <CodeEditorOptions {attributes} xmlns=\"clr-namespace:ICSharpCode.AvalonEdit.AddIn.Options;assembly=ICSharpCode.AvalonEdit.AddIn\" />\n" +
			"  </SerializedObject>\n</Properties>\n");
		string razor = Path.Combine(work, "Page.razor");
		await File.WriteAllTextAsync(razor, RazorSample);
		var ide = await IsolatedIde.StartAsync(configDir);
		try {
			var opened = await ide.InvokeAsync("od.open-file", razor);
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			string colour = await IntColourAsync((action, line) => ide.InvokeAsync(action, line));
			Assert.Equal("#0000FF", colour);   // Light+ keyword blue
		}
		finally { ide.Dispose(); try { Directory.Delete(work, true); } catch (IOException) { } }
	}
}
