#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>The texts of the add-in in the language of the IDE, from the entries AddIns.Git.* of its string resources.</summary>
public static class Texts
{
    public static string L(string key, params object?[] values)
    {
        string text = StringParser.Parse("${res:AddIns.Git." + key + "}");
        // Without the IDE, as in the unit tests, there are no resources.
        if (text.StartsWith("${", StringComparison.Ordinal))
            return string.Join(" ", values.Prepend(key));
        return values.Length == 0 ? text : string.Format(text, values);
    }

    /// <summary>The first names of a list, for a question.</summary>
    public static string Names(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(8)) + (names.Count > 8 ? ", …" : "");
}
