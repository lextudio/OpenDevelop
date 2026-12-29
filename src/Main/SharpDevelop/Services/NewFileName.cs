#nullable enable
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Controls;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>The name the user types in the tree for a new file, which is there already under a name that was free.</summary>
internal static class NewFileName
{
    /// <summary>A name without an extension is one of the project's language, whose extension the file has.</summary>
    public static string Complete(string path, string name) => name.Contains('.') ? name : name + Path.GetExtension(path);

    /// <summary>What is wrong with the name, or null.</summary>
    public static string? Check(string path, string name)
    {
        var oldName = Path.GetFileName(path);
        var newName = Complete(path, name);
        return newName == oldName ? null : InPlaceNameEdit.CheckFileName(newName, oldName, other => Path.Exists(Path.Combine(Path.GetDirectoryName(path)!, other)));
    }

    /// <summary>The name of the module in a new F# file: that of the file as an identifier.</summary>
    public static string ModuleOf(string path)
    {
        var name = string.Concat(Path.GetFileNameWithoutExtension(path).Select(letter => char.IsLetterOrDigit(letter) ? letter : '_'));
        return name.Length > 0 && char.IsLetter(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : "_" + name;
    }
}
