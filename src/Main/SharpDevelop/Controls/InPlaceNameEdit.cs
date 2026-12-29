#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Controls;

/// <summary>
/// The new name the user types in the row of a tree. The row shows an <see cref="InPlaceNameEditor"/> while its item has one of
/// these, so the edit outlives the row, which a tree makes again when it likes.
/// </summary>
internal sealed class InPlaceNameEdit : INotifyPropertyChanged
{
    private readonly Func<string, string?> check;
    private readonly Action<InPlaceNameEdit> finished;
    private string text;

    /// <param name="selectionLength">How much of the name is selected at the start: without the extension of a file, say.</param>
    /// <param name="check">Says what is wrong with a name, or null. It is not asked about the old one or an empty one.</param>
    /// <param name="finished">Called once, at the end.</param>
    public InPlaceNameEdit(string name, int selectionLength, Func<string, string?> check, Action<InPlaceNameEdit> finished)
    {
        OldName = text = name;
        SelectionLength = selectionLength;
        this.check = check;
        this.finished = finished;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string OldName { get; }

    public int SelectionLength { get; }

    public string Text {
        get => text;
        set {
            if (text == value || IsFinished)
                return;
            text = value;
            Error = IsUnchanged ? null : check(Name);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Error)));
        }
    }

    /// <summary>What is wrong with the typed name, shown at the box; null when nothing is. After the end, why the name was not taken.</summary>
    public string? Error { get; private set; }

    public bool IsFinished { get; private set; }

    /// <summary>After the end: the name to give, or null when the old one stays.</summary>
    public string? NewName { get; private set; }

    /// <summary>After the end: whether that was by Escape.</summary>
    public bool IsCanceled { get; private set; }

    private string Name => text.Trim();

    private bool IsUnchanged => Name.Length == 0 || Name == OldName;

    /// <summary>Enter: takes the name. A wrong one stays in the box, and the answer is false.</summary>
    public bool Accept()
    {
        if (!IsFinished && Error != null)
            return false;
        Leave();
        return true;
    }

    /// <summary>The user went elsewhere: takes the name too, unless it is wrong.</summary>
    public void Leave() => Finish(IsUnchanged || Error != null ? null : Name);

    /// <summary>Escape: the old name stays.</summary>
    public void Cancel()
    {
        Error = null;
        IsCanceled = !IsFinished;
        Finish(null);
    }

    private void Finish(string? newName)
    {
        if (IsFinished)
            return;
        IsFinished = true;
        NewName = newName;
        finished(this);
    }

    /// <summary>The length of a file's name up to its first dot, which is what the files of a form have in common. All of a name like .gitignore.</summary>
    public static int LengthWithoutExtension(string fileName) => fileName.IndexOf('.') is > 0 and var dot ? dot : fileName.Length;

    /// <summary>What is wrong with the name of a file or folder, or null. Names Windows does not know are wrong everywhere: a project goes to other computers.</summary>
    /// <param name="exists">Whether another file or folder has the name.</param>
    public static string? CheckFileName(string name, string oldName, Func<string, bool> exists)
    {
        int invalid = name.IndexOfAny([.. Path.GetInvalidFileNameChars(), '/', '\\', ':', '*', '?']);
        if (invalid >= 0)
            return Format("ProjectBrowser.Name.InvalidCharacter", name[invalid]);
        if (name.EndsWith('.'))
            return Format("ProjectBrowser.Name.EndsWithDot");
        if (IsReserved(name))
            return Format("ProjectBrowser.Name.Reserved", name);
        if (!FileUtility.IsValidDirectoryEntryName(name))
            return Format("ProjectBrowser.Name.Invalid");
        // Where the case makes no difference, another case of the old name finds the file itself.
        if (exists(name) && (OperatingSystem.IsLinux() || !name.Equals(oldName, StringComparison.OrdinalIgnoreCase)))
            return Format("ProjectBrowser.Name.Exists", name);
        return null;

        static string Format(string key, params object[] args) => StringParser.Format("${res:" + key + "}", args);
    }

    private static bool IsReserved(string name)
    {
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && stem[3] is >= '1' and <= '9' && (stem.StartsWith("COM") || stem.StartsWith("LPT"));
    }
}
