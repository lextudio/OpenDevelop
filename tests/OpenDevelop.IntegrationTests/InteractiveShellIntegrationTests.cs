using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// F# Interactive and C# Interactive in the Terminal pad, run by the SDK that is selected in Options: each of the supported
/// majors, in an IDE of its own whose only selected SDK is that one (<see cref="IsolatedSdkRoot"/>).
/// </summary>
[Collection("90 SDK selected at startup (isolated IDE)")]
public sealed class InteractiveShellIntegrationTests
{
    const string FSharp = "F# Interactive", CSharp = "C# Interactive";

    [Theory]
    [InlineData(FSharp, 10)]
    [InlineData(FSharp, 11)]
    [InlineData(CSharp, 10)]
    [InlineData(CSharp, 11)]
    public async Task AltEnter_RunsTheEditorsText_InTheSelectedSdk(string name, int sdkMajor)
    {
        var (extension, definition, use, print, answer) = name == FSharp
            ? (".fsx", "let twice x =\n    x * 2", "let value = twice 21 // a comment", "printfn \"value is %d on %d\" value System.Environment.Version.Major", "val twice: x: int -> int")
            : (".cs", "int twice(int x)\n    => x * 2;", "var value = twice(21); // a comment", "Console.WriteLine($\"value is {value} on {Environment.Version.Major}\");", ".     => x * 2;");
        string work = Path.Combine(Path.GetTempPath(), "od-interactive-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(work, "shell" + extension);
        Directory.CreateDirectory(work);
        IsolatedIde? ide = null;
        try
        {
            using var sdk = IsolatedSdkRoot.Create(sdkMajor, work);
            await File.WriteAllTextAsync(file, definition + "\n\n" + use + "\n" + print + "\n", TestContext.Current.CancellationToken);
            ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
            var added = await ide.InvokeAsync("od.sdk.add-custom-root", sdk.Path);
            Assert.True(added.GetProperty("success").GetBoolean(), added.ToString());
            await SdkRootCandidates.SelectAsync(ide, sdk.Path);
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

            // Two lines are one entry, and start the shell.
            Assert.Equal(definition, (await ide.InvokeAsync("od.editor.select", 0, definition.Length)).GetProperty("selectedText").GetString());
            await PressAltEnterAsync();
            await WaitForTerminalAsync(answer);
            var terminal = (await ide.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray().Single(s => s.GetProperty("active").GetBoolean());
            Assert.Equal(name, terminal.GetProperty("name").GetString());

            // Without a selection the caret's line runs, and the caret goes to the next one.
            await ide.InvokeAsync("od.file.set-caret-offset", file, definition.Length + 4);
            await PressAltEnterAsync();
            await PressAltEnterAsync();
            await WaitForTerminalAsync("value is 42 on " + sdkMajor);
            Assert.Single((await ide.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray(), s => s.GetProperty("name").GetString() == name);
            await ide.InvokeAsync("od.terminal.kill");
        }
        finally
        {
            ide?.Dispose();
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        async Task PressAltEnterAsync()
        {
            var pressed = await ide.InvokeAsync("od.keybindings.invoke", "Alt+Enter");
            Assert.True(pressed.GetProperty("executed").GetBoolean(), pressed.ToString());
        }

        async Task WaitForTerminalAsync(string line)
        {
            JsonElement screen = default;
            for (int i = 0; i < 240; i++)
            {
                screen = await ide.InvokeAsync("od.terminal.text");
                if (screen.ToString().Contains(line.Replace(">", "\\u003E")) || screen.ToString().Contains(line))
                    return;
                await Task.Delay(250, TestContext.Current.CancellationToken);
            }
            Assert.Fail($"The terminal does not show '{line}': {screen}");
        }
    }
}
