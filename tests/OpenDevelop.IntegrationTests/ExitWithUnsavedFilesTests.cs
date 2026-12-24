using System.Diagnostics;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>Files that belong to no open solution when the IDE is closed: they must not lose their changes silently.</summary>
public class ExitWithUnsavedFilesTests
{
    const string Asked = "suppressed \"save changes?\" prompt for ";

    [Fact]
    public async Task ExitWithoutASolution_AsksForEachChangedFile_AndStaysWhenCancelled()
    {
        string work = Directory.CreateTempSubdirectory("od-it-exit-").FullName;
        try
        {
            string config = Path.Combine(work, "config");
            string first = Write(work, "first.txt"), second = Write(work, "second.txt"), unchanged = Write(work, "unchanged.txt");
            using var ide = await IsolatedIde.StartAsync(config);
            foreach (string file in new[] { unchanged, first, second })
                await ide.InvokeAsync("od.open-file", file);
            await ChangeAsync(ide, first);
            await ChangeAsync(ide, second);

            // Cancelled: the IDE stays, and so does the change.
            await AnswerAsync(ide, "cancel");
            await ide.InvokeAsync("od.shutdown");
            await WaitAsync(ide, () => Questions(ide).Length == 1);
            Assert.EndsWith("answered Cancel", Questions(ide).Single());
            // An action is answered on the UI thread, so the close has ended before this.
            Assert.True((await ide.InvokeAsync("od.file.is-dirty", first)).GetProperty("isDirty").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.file.is-dirty", second)).GetProperty("isDirty").GetBoolean());
            Assert.Equal("old", File.ReadAllText(first));

            // Saved: one question for each changed file, none for the other, and the IDE ends.
            await AnswerAsync(ide, "save");
            await AnswerAsync(ide, "save");
            await ide.CloseAsync();
            string[] saved = Questions(ide)[1..];
            Assert.Equal(2, saved.Length);
            Assert.All(saved, question => Assert.EndsWith("answered Yes", question));
            Assert.Contains(saved, question => question.Contains("first.txt"));
            Assert.Contains(saved, question => question.Contains("second.txt"));
            Assert.Equal("new", File.ReadAllText(first));
            Assert.Equal("new", File.ReadAllText(second));
            Assert.Equal("old", File.ReadAllText(unchanged));

            // The window layout and the settings are still written after the documents have closed.
            string layout = File.ReadAllText(Path.Combine(config, "layouts", "Default.xml"));
            Assert.True(layout.Contains("ContentId=\"ProjectBrowser\""), "The layout does not name the Projects pad:\n" + layout);
            Assert.Contains("first.txt", File.ReadAllText(Path.Combine(config, "OpenDevelopProperties.xml")));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>An update for the parsed text may still be queued when the file closes. It must not touch the closed editor.</summary>
    [Fact]
    public async Task ClosingAFileRightAfterOpeningIt_ThrowsNothing()
    {
        string work = Directory.CreateTempSubdirectory("od-it-close-").FullName;
        try
        {
            using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
            for (int i = 0; i < 60; i++)
            {
                await ide.InvokeAsync("od.open-file", Write(work, $"file{i}.txt"));
                await Task.Delay(i * 5, TestContext.Current.CancellationToken); // The parse takes a different time on every machine.
                await ide.InvokeAsync("od.close-all-document-views");
            }
            // The action is answered on the UI thread, after what was queued there before.
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            await ide.InvokeAsync("od.close-all-document-views");
            Assert.DoesNotContain("Unhandled dispatcher exception", ide.Output);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static string Write(string folder, string name)
    {
        string file = Path.Combine(folder, name);
        File.WriteAllText(file, "old");
        return file;
    }

    static async Task ChangeAsync(IsolatedIde ide, string file)
        => Assert.True((await ide.InvokeAsync("od.file.replace-text", file, "old", "new")).GetProperty("isDirty").GetBoolean());

    static async Task AnswerAsync(IsolatedIde ide, string answer)
        => Assert.True((await ide.InvokeAsync("od.test.queue-dialog-answer", "save-changes", $"[\"{answer}\"]")).GetProperty("success").GetBoolean());

    static string[] Questions(IsolatedIde ide)
        => ide.Output.Split('\n').Select(line => line.Trim()).Where(line => line.Contains(Asked)).ToArray();

    static async Task WaitAsync(IsolatedIde ide, Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "The IDE did not ask about the unsaved file.\n" + ide.Output);
            await Task.Delay(200);
        }
    }
}
