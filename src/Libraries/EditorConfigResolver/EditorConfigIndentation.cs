namespace OpenDevelop.EditorConfigResolver;

/// <summary>
/// What an effective configuration changes about indentation, given AvalonEdit's single indentation size (indent step and
/// tab-stop width are one value). A null member means the document keeps the Tools > Options value. Immutable.
/// </summary>
public sealed class EditorConfigIndentation
{
    /// <summary>AvalonEdit rejects an IndentationSize above this.</summary>
    public const int MaxSize = 1000;

    public static readonly EditorConfigIndentation None = new(null, null, Array.Empty<string>());

    EditorConfigIndentation(bool? convertTabsToSpaces, int? size, IReadOnlyList<string> notes)
    {
        ConvertTabsToSpaces = convertTabsToSpaces;
        Size = size;
        Notes = notes;
    }

    /// <summary>True for indent_style = space, false for tab, null when the style is not defined.</summary>
    public bool? ConvertTabsToSpaces { get; }

    /// <summary>The IndentationSize to use, or null when the configuration defines no size that applies.</summary>
    public int? Size { get; }

    /// <summary>Adjustments made while applying (a clamped size), for the effective-settings report.</summary>
    public IReadOnlyList<string> Notes { get; }

    public bool IsDefined => ConvertTabsToSpaces.HasValue || Size.HasValue;

    /// <summary>
    /// Space style uses indent_size; tab style uses tab_width (one tab is one level) and falls back to indent_size. A style the
    /// configuration does not define is taken from <paramref name="baselineConvertTabsToSpaces"/> (the Tools > Options value).
    /// </summary>
    public static EditorConfigIndentation From(EffectiveEditorConfiguration configuration, bool baselineConvertTabsToSpaces)
    {
        bool? convert = configuration.IndentStyle switch
        {
            EditorConfigIndentStyle.Space => true,
            EditorConfigIndentStyle.Tab => false,
            _ => null,
        };
        var spaces = convert ?? baselineConvertTabsToSpaces;
        var size = spaces ? configuration.IndentSize : configuration.TabWidth ?? configuration.IndentSize;
        var notes = new List<string>();
        if (size > MaxSize)
        {
            notes.Add($"indentation size {size} is above the editor's limit and was reduced to {MaxSize}");
            size = MaxSize;
        }
        return convert is null && size is null ? None : new EditorConfigIndentation(convert, size, notes);
    }
}
