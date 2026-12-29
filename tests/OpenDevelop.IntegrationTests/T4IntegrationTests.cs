using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("20 General workbench fixture")]
public sealed class T4IntegrationTests
{
    readonly OpenDevelopAppFixture _app;

    public T4IntegrationTests(OpenDevelopAppFixture app) => _app = app;

    [Fact]
    public async Task CSharpOutputTemplate_HighlightsBodyAndControlCode_AndGeneratesFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-t4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var projectPath = Path.Combine(directory, "T4Fixture.csproj");
        var templatePath = Path.Combine(directory, "Generated.tt");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><None Update=\"Generated.tt\" Generator=\"TextTemplatingFileGenerator\" /></ItemGroup></Project>");
        File.WriteAllText(templatePath, "<#@ template language=\"C#\" #>\n<#@ output extension=\".cs\" #>\npublic class Generated { public string Name => \"Hello\"; }\n<# int answer = 42; #>\n");
        try
        {
            var opened = await _app.ReopenSolutionAsync(projectPath);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var editor = await _app.InvokeAsync("od.open-file", templatePath);
            Assert.True(editor.GetProperty("opened").GetBoolean(), editor.ToString());
            await AssertColouredAsync(3, "class");
            await AssertColouredAsync(4, "int");
            await AssertColouredAsync(4, "<#");

            var generated = Path.Combine(directory, "Generated.cs");
            // Tools > Process T4 Templates, an extension command that runs each template's custom tool in the add-in host.
            var command = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.TextTemplating.GenerateT4Command");
            Assert.True(command.GetProperty("ran").GetBoolean(), command.ToString());
            for (var attempt = 0; attempt < 300 && !File.Exists(generated); attempt++)
                await Task.Delay(100);
            Assert.True(File.Exists(generated), "T4 command did not generate Generated.cs: " + command);
            Assert.Contains("public class Generated", File.ReadAllText(generated));
            // The wildcards of the SDK bring both files, so the project file only says what is special about them.
            var saved = "";
            for (var attempt = 0; attempt < 100 && !saved.Contains("DependentUpon"); attempt++)
            {
                await Task.Delay(100);
                saved = File.ReadAllText(projectPath);
            }
            Assert.Contains("<LastGenOutput>Generated.cs</LastGenOutput>", saved);
            Assert.Contains("<Compile Update=\"Generated.cs\">", saved);
            Assert.Contains("<DependentUpon>Generated.tt</DependentUpon>", saved);
            Assert.DoesNotContain("Include=\"Generated.cs\"", saved);

            // Saving the changed template writes its output again: the file is known as the template's own.
            var renamed = await _app.InvokeAsync("od.file.replace-text", templatePath, "Hello", "Second");
            Assert.True(renamed.GetProperty("success").GetBoolean(), renamed.ToString());
            await _app.InvokeAsync("od.file.save", templatePath);
            for (var attempt = 0; attempt < 300 && !File.ReadAllText(generated).Contains("Second"); attempt++)
                await Task.Delay(100);
            Assert.Contains("Second", File.ReadAllText(generated));

            File.WriteAllText(Path.Combine(directory, "Plain.tt"), "<#@ template language=\"C#\" #>\n<#@ output extension=\".txt\" #>\nclass is literal output text\n<# int answer = 42; #>\n");
            editor = await _app.InvokeAsync("od.open-file", Path.Combine(directory, "Plain.tt"));
            Assert.True(editor.GetProperty("opened").GetBoolean(), editor.ToString());
            // A .txt output has no output grammar: the literal text stays uncoloured, the control block is C#.
            await AssertColouredAsync(4, "int");
            await AssertColouredAsync(3, "class", expected: false);

            var replaced = await _app.InvokeAsync("od.file.replace-text", Path.Combine(directory, "Plain.tt"),
                "extension=\".txt\"", "extension=\".cs\"");
            Assert.True(replaced.GetProperty("success").GetBoolean(), replaced.ToString());
            await AssertColouredAsync(3, "class");

            var unregisteredPath = Path.Combine(directory, "Unregistered.tt");
            File.WriteAllText(unregisteredPath, "<#@ template language=\"Unregistered\" #>\n<#@ output extension=\".cs\" #>\npublic class OutputOnly { }\n");
            editor = await _app.InvokeAsync("od.open-file", unregisteredPath);
            Assert.True(editor.GetProperty("opened").GetBoolean(), editor.ToString());
            await AssertColouredAsync(3, "class");

            var neutralPath = Path.Combine(directory, "Neutral.tt");
            File.WriteAllText(neutralPath, "<#@ template language=\"Unregistered\" #>\n<#@ output extension=\".unknown\" #>\nclass remains template text\n");
            editor = await _app.InvokeAsync("od.open-file", neutralPath);
            Assert.True(editor.GetProperty("opened").GetBoolean(), editor.ToString());
            await AssertColouredAsync(3, "class", expected: false);
        }
        finally
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await TestFolder.TryDeleteAsync(directory);
        }
    }

    [Fact]
    public async Task VBAndFSharpTemplates_HighlightControlCodeAndOutputIndependently()
    {
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-t4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var projectPath = Path.Combine(directory, "T4Fixture.csproj");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        try
        {
            var opened = await _app.ReopenSolutionAsync(projectPath);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

            var vbPath = Path.Combine(directory, "Generated.vb.tt");
            File.WriteAllText(vbPath, "<#@ template language=\"VB\" #>\n<#@ output extension=\".vb\" #>\nPublic Class Generated\nEnd Class\n<# Dim answer As Integer = 42 #>\n");
            var editor = await _app.InvokeAsync("od.open-file", vbPath);
            Assert.True(editor.GetProperty("opened").GetBoolean(), editor.ToString());
            await AssertColouredAsync(3, "Class");
            await AssertColouredAsync(5, "Dim");

            // T4 has no F# template language: C# control blocks generating an F# file.
            var fsPath = Path.Combine(directory, "Generated.fs.tt");
            File.WriteAllText(fsPath, "<#@ template language=\"C#\" #>\n<#@ output extension=\".fs\" #>\nlet answer = 42\n<# int count = 1; #>\n");
            editor = await _app.InvokeAsync("od.open-file", fsPath);
            Assert.True(editor.GetProperty("opened").GetBoolean(), editor.ToString());
            await AssertColouredAsync(3, "let");
            await AssertColouredAsync(4, "int");
            // The control block ends at "#>": it must close even though C# would otherwise still be inside a statement.
            await AssertColouredAsync(4, "#>");
        }
        finally
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await TestFolder.TryDeleteAsync(directory);
        }
    }

    // Waits until the TextMate tokens of a line contain the text, then checks whether that text is coloured. A
    // negative check settles briefly first so that a not-yet-run tokenizer is not mistaken for "uncoloured".
    async Task AssertColouredAsync(int line, string text, bool expected = true)
    {
        JsonElement state = default;
        bool present = false, coloured = false;
        for (int i = 0; i < 60; i++) {
            state = await _app.InvokeAsync("od.active-editor.textmate", line);
            var tokens = state.TryGetProperty("tokens", out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
            var matching = tokens.Where(token => token.GetProperty("text").GetString()?.Contains(text, StringComparison.Ordinal) == true).ToArray();
            present = state.GetProperty("usesTextMate").GetBoolean() && matching.Length > 0;
            coloured = matching.Any(token => !string.IsNullOrEmpty(token.GetProperty("foreground").GetString()));
            if (present && coloured == expected) {
                if (expected) return;
                await Task.Delay(500);
                state = await _app.InvokeAsync("od.active-editor.textmate", line);
                coloured = state.GetProperty("tokens").EnumerateArray().Any(token =>
                    token.GetProperty("text").GetString()?.Contains(text, StringComparison.Ordinal) == true
                    && !string.IsNullOrEmpty(token.GetProperty("foreground").GetString()));
                if (!coloured) return;
            }
            await Task.Delay(250);
        }
        Assert.Fail($"'{text}' on line {line} is {(expected ? "not coloured" : "coloured")} (present: {present}). State: {state}");
    }
}
