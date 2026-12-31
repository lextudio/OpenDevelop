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

    /// <summary>"3 days ago", "just now", "2 years ago": coarse, for the row above a member (doc/technotes/openlens.md §10.4).</summary>
    public static string Ago(DateTimeOffset time, DateTimeOffset now)
    {
        var passed = now - time;
        if (passed.TotalSeconds < 60)
            return L("Ago.Now");
        if (passed.TotalMinutes < 60)
            return Count("Minute", passed.TotalMinutes);
        if (passed.TotalHours < 24)
            return Count("Hour", passed.TotalHours);
        if (passed.TotalDays < 30)
            return Count("Day", passed.TotalDays);
        if (passed.TotalDays < 365)
            return Count("Month", passed.TotalDays / 30);
        return Count("Year", passed.TotalDays / 365);

        static string Count(string unit, double value) => StringParser.FormatCount("AddIns.Git.Ago." + unit, (int)value);
    }

    /// <summary>The first names of a list, for a question.</summary>
    public static string Names(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(8)) + (names.Count > 8 ? ", …" : "");
}
