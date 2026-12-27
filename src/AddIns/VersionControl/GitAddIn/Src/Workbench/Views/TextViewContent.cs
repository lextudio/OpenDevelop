#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>A tab with a file as it was in a commit. The next one takes its place.</summary>
sealed class TextViewContent : AbstractViewContent
{
    static TextViewContent? current;

    readonly TextEditor editor = new() { IsReadOnly = true, ShowLineNumbers = true };

    TextViewContent()
    {
        var options = SD.EditorControlService.GlobalOptions;
        editor.FontFamily = new FontFamily(options.FontFamily);
        editor.FontSize = options.FontSize;
        editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        editor.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
        editor.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
    }

    public override object Control => editor;

    /// <param name="path">Its extension tells the language.</param>
    public static void Show(string title, string text, string path)
    {
        bool isNew = current == null || current.IsDisposed || !SD.Workbench.ViewContentCollection.Contains(current);
        if (isNew)
            current = new TextViewContent();
        var view = current!;
        view.editor.Text = text;
        SD.EditorControlService.ApplySyntaxHighlighting(view.editor, Path.GetExtension(path));
        view.editor.ScrollToHome();
        // "${" in a file's name must not be read as a string resource.
        view.TabPageText = view.TitleName = title.Replace("${", "$ {", StringComparison.Ordinal);
        if (isNew)
            SD.Workbench.ShowView(view);
        else
            view.WorkbenchWindow?.SelectWindow();
    }

    public override void Dispose()
    {
        if (current == this)
            current = null;
        base.Dispose();
    }
}
