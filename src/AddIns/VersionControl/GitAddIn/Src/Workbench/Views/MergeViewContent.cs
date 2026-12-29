#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>The tab that merges a file. It edits the file like an editor does, so the IDE saves it, asks before it is closed, and
/// reads it again when something else changed it.</summary>
sealed class MergeViewContent : AbstractViewContent, IWholeFileView, IFileDocumentProvider
{
    static readonly UTF8Encoding strict = new(false, true);
    static readonly byte[] mark = [0xEF, 0xBB, 0xBF];

    bool hasMark;

    MergeViewContent(OpenedFile file)
    {
        string title = L("TabMerge", Path.GetFileName(file.FileName));
        // "${" in a file's name must not be read as a string resource.
        TabPageText = TitleName = title.Replace("${", "$ {", StringComparison.Ordinal);
        View.Edited += () => PrimaryFile?.MakeDirty();
        View.Resolved += () => RepositorySession.Current.Guard(async () => {
            PrimaryFile.SaveToDisk();
            var session = RepositorySession.Current;
            string path = View.Source!.Conflict.Path;
            if (await session.StageAsync(session.Changes(Repositories.ChangeArea.Unstaged).Where(change => change.Path == path).ToList()))
                WorkbenchWindow?.CloseWindow(false);
        });
        // Last, because it may read the file at once.
        Files.Add(file);
    }

    public MergeView View { get; } = new();

    public override object Control => View;

    public static MergeViewContent? Current => SD.Workbench.ActiveViewContent as MergeViewContent
        ?? SD.Workbench.ViewContentCollection.OfType<MergeViewContent>().LastOrDefault();

    /// <summary>The text can be shown and saved again as the same bytes.</summary>
    public static bool CanEdit(string path) => File.Exists(path) && Decode(File.ReadAllBytes(path)).Text is { } text && !text.Contains('\0');

    public static void Show(MergeSource source)
    {
        var name = FileName.Create(Path.Combine(source.Repository.Root, source.Conflict.Path));
        var content = SD.Workbench.ViewContentCollection.OfType<MergeViewContent>().FirstOrDefault(view => view.PrimaryFileName == name);
        if (content == null) {
            var file = SD.FileService.GetOrCreateOpenedFile(name);
            content = new MergeViewContent(file);
            SD.Workbench.ShowView(content);
        } else {
            content.WorkbenchWindow?.SelectWindow();
        }
        // The next step of a rebase may have the same file with other sides.
        if (content.View.Source is not { } shown || shown.Conflict != source.Conflict || shown.Names != source.Names)
            content.View.Show(source);
    }

    /// <summary>The text for others, such as the language service, while this is the file's current view.</summary>
    public IDocument? GetDocumentForFile(OpenedFile file) => file == PrimaryFile ? View.Document : null;

    public override object? GetService(Type serviceType) => serviceType == typeof(IFileDocumentProvider) ? this : base.GetService(serviceType);

    public override void Load(OpenedFile file, Stream stream)
    {
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var (text, hasMark) = Decode(bytes.ToArray());
        this.hasMark = hasMark;
        View.Load(text ?? Encoding.UTF8.GetString(bytes.ToArray()), text != null);
    }

    public override void Save(OpenedFile file, Stream stream)
    {
        if (hasMark)
            stream.Write(mark);
        stream.Write(strict.GetBytes(View.Text));
    }

    /// <returns>No text when it is not UTF-8.</returns>
    static (string? Text, bool HasMark) Decode(byte[] bytes)
    {
        bool hasMark = bytes.AsSpan().StartsWith(mark);
        try {
            return (strict.GetString(bytes.AsSpan(hasMark ? mark.Length : 0)), hasMark);
        } catch (DecoderFallbackException) {
            return (null, hasMark);
        }
    }

    public override void Dispose()
    {
        View.Dispose();
        base.Dispose();
    }
}
