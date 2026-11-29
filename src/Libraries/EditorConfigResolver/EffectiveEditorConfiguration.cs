namespace OpenDevelop.EditorConfigResolver;

public enum EditorConfigIndentStyle { Space, Tab }

public enum EditorConfigEndOfLine { Lf, CrLf, Cr }

/// <summary>
/// The EditorConfig result for one document path. Typed values are null when the effective configuration does not
/// define a usable value; the caller then keeps its own default (Tools > Options). Immutable.
/// </summary>
public sealed class EffectiveEditorConfiguration
{
    public static EffectiveEditorConfiguration Empty(string? documentPath = null) =>
        new(documentPath, new Dictionary<string, string>(), new Dictionary<string, string>(), Array.Empty<string>());

    public EffectiveEditorConfiguration(
        string? documentPath,
        IReadOnlyDictionary<string, string> rawProperties,
        IReadOnlyDictionary<string, string> sources,
        IReadOnlyList<string> diagnostics)
    {
        DocumentPath = documentPath;
        RawProperties = rawProperties;
        Sources = sources;
        Diagnostics = diagnostics;
        var issues = new List<string>(diagnostics);
        IndentStyle = Parse(rawProperties, "indent_style", issues, v => v switch
        {
            "tab" => EditorConfigIndentStyle.Tab,
            "space" => EditorConfigIndentStyle.Space,
            _ => (EditorConfigIndentStyle?)null,
        });
        TabWidth = Parse(rawProperties, "tab_width", issues, PositiveInt);
        // indent_size = tab means "the tab width"; with no tab width there is nothing to resolve and the caller's default
        // stays. That is a valid declaration, not an invalid value.
        if (rawProperties.TryGetValue("indent_size", out var rawIndentSize) && rawIndentSize == "tab")
        {
            IndentSize = TabWidth;
            if (TabWidth is null)
                issues.Add("indent_size = tab: no tab_width is defined, so the Tools > Options indent size stays in force");
        }
        else
        {
            IndentSize = Parse(rawProperties, "indent_size", issues, PositiveInt);
        }
        EndOfLine = Parse(rawProperties, "end_of_line", issues, v => v switch
        {
            "lf" => EditorConfigEndOfLine.Lf,
            "crlf" => EditorConfigEndOfLine.CrLf,
            "cr" => EditorConfigEndOfLine.Cr,
            _ => (EditorConfigEndOfLine?)null,
        });
        Charset = Parse(rawProperties, "charset", issues, v => v is "latin1" or "utf-8" or "utf-8-bom" or "utf-16be" or "utf-16le" ? v : null);
        InsertFinalNewline = Parse(rawProperties, "insert_final_newline", issues, Bool);
        TrimTrailingWhitespace = Parse(rawProperties, "trim_trailing_whitespace", issues, Bool);
        // AvalonEdit has one indentation size (indent step and tab-stop width), so these combinations cannot both be honoured.
        if (IndentStyle == EditorConfigIndentStyle.Space && rawProperties.ContainsKey("tab_width") && IndentSize is { } size && TabWidth is { } width && size != width)
            issues.Add($"indent_style = space with indent_size = {size} and tab_width = {width}: the editor has one indentation size, indent_size is used and tab_width has no effect");
        if (IndentStyle == EditorConfigIndentStyle.Tab && rawProperties.TryGetValue("indent_size", out var explicitSize) && explicitSize != "tab" && IndentSize is { } step && TabWidth is { } tab && step != tab)
            issues.Add($"indent_style = tab with indent_size = {step} and tab_width = {tab}: the editor has one indentation size, tab_width is used and indent_size has no effect");
        Diagnostics = issues;
        var resolved = new List<string>();
        if (IndentStyle is not null) resolved.Add("indent_style");
        if (IndentSize is not null) resolved.Add("indent_size");
        if (TabWidth is not null) resolved.Add("tab_width");
        if (EndOfLine is not null) resolved.Add("end_of_line");
        if (Charset is not null) resolved.Add("charset");
        if (InsertFinalNewline is not null) resolved.Add("insert_final_newline");
        if (TrimTrailingWhitespace is not null) resolved.Add("trim_trailing_whitespace");
        ResolvedKeys = resolved;
    }

    /// <summary>The supported properties whose value was valid and resolved, in a fixed order. A key in
    /// <see cref="RawProperties"/> that is missing here was ignored (see <see cref="Diagnostics"/>).</summary>
    public IReadOnlyList<string> ResolvedKeys { get; }

    /// <summary>The canonical path this was resolved for; null for an untitled document.</summary>
    public string? DocumentPath { get; }

    /// <summary>Every effective key with its lower-cased value, supported or not.</summary>
    public IReadOnlyDictionary<string, string> RawProperties { get; }

    /// <summary>For each key in <see cref="RawProperties"/>, the .editorconfig file that supplied the winning value.</summary>
    public IReadOnlyDictionary<string, string> Sources { get; }

    /// <summary>Invalid values and unsupported-but-valid combinations, for Show Effective Settings.</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    public EditorConfigIndentStyle? IndentStyle { get; }
    public int? IndentSize { get; }
    public int? TabWidth { get; }
    public EditorConfigEndOfLine? EndOfLine { get; }
    public string? Charset { get; }
    public bool? InsertFinalNewline { get; }
    public bool? TrimTrailingWhitespace { get; }

    static T? Parse<T>(IReadOnlyDictionary<string, string> raw, string key, List<string> issues, Func<string, T?> convert)
        where T : struct
    {
        if (!raw.TryGetValue(key, out var value)) return null;
        var result = convert(value);
        if (result is null) issues.Add($"{key} = {value}: not a valid value, ignored");
        return result;
    }

    static string? Parse(IReadOnlyDictionary<string, string> raw, string key, List<string> issues, Func<string, string?> convert)
    {
        if (!raw.TryGetValue(key, out var value)) return null;
        var result = convert(value);
        if (result is null) issues.Add($"{key} = {value}: not a valid value, ignored");
        return result;
    }

    static int? PositiveInt(string v) =>
        int.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    static bool? Bool(string v) => v switch { "true" => true, "false" => false, _ => null };
}
