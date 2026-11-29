using System.Text;

namespace OpenDevelop.EditorConfigResolver;

/// <summary>Plain-text explanation of an effective configuration, for Show Effective Settings.</summary>
public static class EditorConfigReport
{
    static readonly HashSet<string> Supported = new(StringComparer.Ordinal)
    {
        "indent_style", "indent_size", "tab_width", "end_of_line", "charset", "insert_final_newline", "trim_trailing_whitespace",
    };

    public static string Format(EffectiveEditorConfiguration c)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Document: " + (c.DocumentPath ?? "(untitled)"));
        if (c.RawProperties.Count == 0 && c.Diagnostics.Count == 0)
        {
            sb.AppendLine("No .editorconfig applies; the Tools > Options values are in force.");
            return sb.ToString();
        }

        sb.AppendLine();
        sb.AppendLine("Resolved values for the properties this IDE understands (a property not listed follows Tools > Options):");
        var any = false;
        foreach (var key in c.ResolvedKeys)
        {
            any = true;
            sb.AppendLine($"  {key} = {c.RawProperties[key]}    [{Source(c, key)}]");
        }
        if (!any) sb.AppendLine("  (none)");

        var other = c.RawProperties.Keys.Where(k => !Supported.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (other.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Other keys, not interpreted by the editor (left to language services):");
            foreach (var key in other) sb.AppendLine($"  {key} = {c.RawProperties[key]}    [{Source(c, key)}]");
        }

        if (c.Diagnostics.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Notes (ignored values, unsupported combinations):");
            foreach (var d in c.Diagnostics) sb.AppendLine("  " + d);
        }
        return sb.ToString();
    }

    static string Source(EffectiveEditorConfiguration c, string key) =>
        c.Sources.TryGetValue(key, out var path) ? path : "implied";
}
