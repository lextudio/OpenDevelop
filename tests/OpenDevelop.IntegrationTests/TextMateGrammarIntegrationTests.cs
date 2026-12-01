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
}
