using System.Text;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// .editorconfig save rules in the running IDE (doc/technotes/editorconfig.md, stage 3): trim_trailing_whitespace and
/// insert_final_newline change the bytes that reach the disk when a document is SAVED, and nothing else. A unit test of the
/// transform cannot show the part that matters here: that opening a file never rewrites it, that the real save path
/// (OpenedFile -> AvalonEditViewContent.Save -> CodeEditor.Save) applies the rules of the document's own configuration, that the
/// open document, its undo history and its dirty state are not touched, and that a file with no rule is saved as before.
///
/// The IDE runs in its own -configdir; the files live in a temporary tree whose .editorconfig is root = true.
/// </summary>
[Collection("94 EditorConfig save rules (isolated IDE)")]
public sealed class EditorConfigSaveIntegrationTests
{
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>The file's text with a leading UTF-8 byte order mark removed: the IDE's default encoding may write one, which is
    /// not what these rules are about.</summary>
    static string ReadDisk(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Utf8.GetString(bytes, skip, bytes.Length - skip);
    }

    [Fact]
    public async Task SavingAppliesTheDocumentsRules_OpeningNeverRewrites_AndTheDocumentIsLeftAlone()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-editorconfig-save-" + Guid.NewGuid().ToString("N"));
        string configDir = Path.Combine(work, "config");
        string repo = Path.Combine(work, "repo");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(repo);
        await File.WriteAllTextAsync(Path.Combine(configDir, "OpenDevelopProperties.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n</Properties>\n");
        await File.WriteAllTextAsync(Path.Combine(repo, ".editorconfig"),
            "root = true\n\n[trim.txt]\ntrim_trailing_whitespace = true\n\n[final.txt]\ninsert_final_newline = true\n\n" +
            "[both.txt]\ntrim_trailing_whitespace = true\ninsert_final_newline = true\n\n[nofinal.txt]\ninsert_final_newline = false\n\n" +
            "[crlf.txt]\ninsert_final_newline = true\n");

        // file -> (content on disk at the start, edit (old -> new), what the open document then holds, what must be saved)
        var cases = new (string Name, string Initial, string Old, string New, string InDocument, string Saved)[]
        {
            ("trim.txt",    "a  \nb\t\n",     "a", "A", "A  \nb\t\n",   "A\nb\n"),
            ("final.txt",   "a\nb",           "a", "A", "A\nb",         "A\nb\n"),
            ("both.txt",    "x  \ny  ",       "x", "X", "X  \ny  ",     "X\ny\n"),
            ("nofinal.txt", "a\nb\n\n",       "b", "c", "a\nc\n\n",     "a\nc"),
            ("crlf.txt",    "a\r\nb",         "a", "A", "A\r\nb",       "A\r\nb\r\n"),
            ("none.txt",    "a  \nb",         "a", "A", "A  \nb",       "A  \nb"),   // no rule matches: saved exactly as before
        };
        foreach (var c in cases)
            await File.WriteAllBytesAsync(Path.Combine(repo, c.Name), Utf8.GetBytes(c.Initial));

        var ide = await IsolatedIde.StartAsync(configDir);
        try
        {
            // 1. Opening (and so loading) rewrites nothing: every file is byte-for-byte what was written.
            foreach (var c in cases)
            {
                var open = await ide.InvokeAsync("od.open-file", Path.Combine(repo, c.Name));
                Assert.True(open.GetProperty("opened").GetBoolean(), open.ToString());
                Assert.Equal(c.Initial, ReadDisk(Path.Combine(repo, c.Name)));
            }

            foreach (var c in cases)
            {
                string path = Path.Combine(repo, c.Name);

                // 2. A real edit makes the document dirty. Its text is exactly the edit; no rule has touched it.
                var edit = await ide.InvokeAsync("od.file.replace-text", path, c.Old, c.New);
                Assert.True(edit.GetProperty("success").GetBoolean(), edit.ToString());
                Assert.True(edit.GetProperty("isDirty").GetBoolean(), c.Name);

                // 3. Saving writes the rules' result to disk and marks the file clean.
                var save = await ide.InvokeAsync("od.file.save", path);
                Assert.True(save.GetProperty("success").GetBoolean(), save.ToString());
                Assert.False(save.GetProperty("isDirty").GetBoolean(), c.Name);
                Assert.Equal(c.Saved, ReadDisk(path));

                // 4. The open document still holds what the user typed: the rules are applied to the written text only, so
                //    there is no extra edit, nothing to undo and nothing that makes the clean file dirty again.
                var buffer = await ide.InvokeAsync("od.file.query-vs-text-buffer", path);
                Assert.Equal(c.InDocument, buffer.GetProperty("text").GetString());

                // 5. The undo history holds the user's edit and nothing else: one Undo restores the text from before it, and
                //    then there is nothing left to undo, so the save added no entry of its own.
                var undo = await ide.InvokeAsync("od.editor.editing-command", "Undo");
                Assert.True(undo.GetProperty("executed").GetBoolean(), c.Name);
                Assert.Equal(c.Initial, undo.GetProperty("text").GetString());
                Assert.False(undo.GetProperty("canUndo").GetBoolean(), c.Name);
            }
        }
        finally
        {
            ide.Dispose();
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task SaveAs_AppliesTheRulesOfTheDestination_NotOfTheSource()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-editorconfig-saveas-" + Guid.NewGuid().ToString("N"));
        string configDir = Path.Combine(work, "config");
        string from = Path.Combine(work, "from");
        string to = Path.Combine(work, "to");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(from);
        Directory.CreateDirectory(to);
        await File.WriteAllTextAsync(Path.Combine(configDir, "OpenDevelopProperties.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n</Properties>\n");
        // The source directory trims; the destination adds a final newline and does not trim.
        await File.WriteAllTextAsync(Path.Combine(from, ".editorconfig"), "root = true\n\n[*.txt]\ntrim_trailing_whitespace = true\n");
        await File.WriteAllTextAsync(Path.Combine(to, ".editorconfig"), "root = true\n\n[*.txt]\ninsert_final_newline = true\n");
        string source = Path.Combine(from, "doc.txt");
        string target = Path.Combine(to, "doc.txt");
        await File.WriteAllTextAsync(source, "x  \ny");

        var ide = await IsolatedIde.StartAsync(configDir);
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-file", source)).GetProperty("opened").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.file.replace-text", source, "y", "Y")).GetProperty("success").GetBoolean());

            // Save As writes the destination's rules: a final newline, and the trailing spaces of the first line are kept. The
            // source directory's rule would have given "x\nY" instead.
            var saved = await ide.InvokeAsync("od.file.save-as", source, target);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            Assert.Equal("x  \nY\n", ReadDisk(target));
            Assert.Equal("x  \ny", ReadDisk(source)); // the original is untouched

            // The open document now belongs to the destination, so an ordinary save keeps using its rules.
            Assert.True((await ide.InvokeAsync("od.file.replace-text", target, "Y", "Z")).GetProperty("success").GetBoolean());
            Assert.False((await ide.InvokeAsync("od.file.save", target)).GetProperty("isDirty").GetBoolean());
            Assert.Equal("x  \nZ\n", ReadDisk(target));
        }
        finally
        {
            ide.Dispose();
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
