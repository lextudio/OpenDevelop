using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>The completion and quick info sources of extensions, shown by the IDE's editor: out of process (the sample) and in process.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class ExtensionCompletionTests
{
    readonly OpenDevelopAppFixture _app;

    public ExtensionCompletionTests(OpenDevelopAppFixture app) => _app = app;

    async Task<JsonElement> CompletionAsync(string selected)
    {
        JsonElement status = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            status = await _app.InvokeAsync("od.editor.completion-status");
            return status.GetProperty("open").GetBoolean() && status.ToString().Contains(selected, StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(60)), $"no completion window with '{selected}': {status}");
        return status;
    }

    async Task WithFileAsync(string extension, string text, Func<string, Task> test)
    {
        var directory = Directory.CreateTempSubdirectory("od-completion-").FullName;
        try
        {
            var file = Path.Combine(directory, "document" + extension);
            await File.WriteAllTextAsync(file, text);
            Assert.True((await _app.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            await test(file);
        }
        finally
        {
            await _app.InvokeAsync("od.close-all-document-views");
            Directory.Delete(directory, true);
        }
    }

    // The sample's sources run in the add-in host process.
    [Fact]
    public Task CompletionSource_OutOfProcess_ShowsItsList_AndItsToolTip() => WithFileAsync(".sample", "to ", async file =>
    {
        await _app.InvokeAsync("od.editor.type-text", "@", 3);
        var status = await CompletionAsync("ada");
        Assert.Equal(2, status.GetProperty("totalCount").GetInt32());
        await _app.InvokeAsync("od.editor.type-text", "some");
        await CompletionAsync("someone");

        // Ctrl+Space asks anew, for the name typed so far.
        Assert.True((await _app.InvokeAsync("od.editor.complete")).GetProperty("success").GetBoolean());
        Assert.Equal("some", (await CompletionAsync("someone")).GetProperty("typed").GetString());

        // ';' chooses the item, whose text the source gives only now, and is typed behind it.
        string line = null!;
        await _app.InvokeAsync("od.editor.type-text", ";");
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            line = (await _app.InvokeAsync("od.editor.type-text", "")).GetProperty("lineText").GetString()!;
            return line == "to @someone-resolved;";
        }, TimeSpan.FromSeconds(30)), "the chosen item's text is missing: " + line);

        var toolTip = await _app.InvokeAsync("od.editor.tooltip", 3);
        Assert.Equal("Sample: a name follows", toolTip.GetProperty("text").GetString());
        Assert.False((await _app.InvokeAsync("od.editor.tooltip", 0)).GetProperty("handled").GetBoolean());
    });

    // The XML editor completes from its schemas: an element after '<', filtered as its name is typed.
    [Fact]
    public Task XmlCompletion_OffersTheElementsOfTheSchema() => WithFileAsync(".xsd",
        "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\">\n\n</xs:schema>\n", async file =>
    {
        await _app.InvokeAsync("od.editor.type-text", "<", (await File.ReadAllTextAsync(file)).IndexOf("\n\n", StringComparison.Ordinal) + 1);
        await CompletionAsync("xs:");
        await _app.InvokeAsync("od.editor.type-text", "xs:complexT");
        await CompletionAsync("xs:complexType");
        await _app.InvokeAsync("od.editor.type-text", "ype ");
        // An attribute is inserted with its quotes, and the caret goes between them.
        await _app.InvokeAsync("od.editor.type-text", "na");
        await CompletionAsync("name");
        var typed = await _app.InvokeAsync("od.editor.type-text", "=");
        Assert.Contains("name=\"=\"", typed.GetProperty("lineText").GetString());
    });

    // The Resource Toolkit completes a key after "${res:" and shows the value of the key at the mouse.
    [Fact]
    public async Task ResourceKeys_AreCompleted_AndDescribed()
    {
        var directory = Directory.CreateTempSubdirectory("od-resource-").FullName;
        try
        {
            var project = Path.Combine(directory, "Resources.csproj");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
            await File.WriteAllTextAsync(Path.Combine(directory, "StringResources.resx"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><root><resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>"
                + "<resheader name=\"version\"><value>2.0</value></resheader>"
                + "<resheader name=\"reader\"><value>System.Resources.ResXResourceReader, System.Windows.Forms</value></resheader>"
                + "<resheader name=\"writer\"><value>System.Resources.ResXResourceWriter, System.Windows.Forms</value></resheader>"
                + "<data name=\"Demo.Known\" xml:space=\"preserve\"><value>The known value</value></data></root>");
            var source = Path.Combine(directory, "Keys.cs");
            string text = "class Keys\n{\n\tconst string A = \"${res:Demo.Known}\";\n\tconst string B = \"\";\n\tobject C = ResourceService.GetString();\n}\n";
            await File.WriteAllTextAsync(source, text);
            Assert.True((await _app.InvokeAsync("od.open-solution", project)).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.open-file", source)).GetProperty("opened").GetBoolean());

            JsonElement toolTip = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                toolTip = await _app.InvokeAsync("od.editor.tooltip", text.IndexOf("Known", StringComparison.Ordinal));
                return toolTip.ToString().Contains("The known value", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(60)), "no tooltip for the key: " + toolTip);

            await _app.InvokeAsync("od.editor.type-text", "${res:", text.IndexOf("\"\"", StringComparison.Ordinal) + 1);
            await CompletionAsync("Demo.Known");
            // The '.' continues the key.
            await _app.InvokeAsync("od.editor.type-text", "Demo.K");
            var status = await CompletionAsync("Demo.Known");
            Assert.Equal(1, status.GetProperty("count").GetInt32());

            // In C#, the string literal that names a key is completed as well, up to its closing quote.
            string now = text.Replace("\"\"", "\"${res:Demo.K\"", StringComparison.Ordinal);
            await _app.InvokeAsync("od.editor.type-text", "\"", now.IndexOf("GetString(", StringComparison.Ordinal) + "GetString(".Length);
            await CompletionAsync("Demo.Known");
            await _app.InvokeAsync("od.editor.type-text", "Demo.K");
            var typed = await _app.InvokeAsync("od.editor.type-text", ")");
            Assert.Contains("GetString(\"Demo.Known\")", typed.GetProperty("lineText").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.close-all-document-views");
            await _app.InvokeAsync("od.close-solution");
            Directory.Delete(directory, true);
        }
    }
}
