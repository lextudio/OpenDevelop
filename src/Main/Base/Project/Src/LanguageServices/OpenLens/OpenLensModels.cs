#nullable enable
using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.LanguageServices.OpenLens
{
    /// <summary>
    /// A span within a document. Line/column (<see cref="TextSpan"/>), not offset+length: an anchor
    /// provider only has what <see cref="ILanguageService.GetDocumentOutlineAsync"/> already gives
    /// it, and has no live document buffer to convert a line/column position into an offset with -
    /// that conversion is the editor host's job (it has the buffer), same as every other
    /// <see cref="ILanguageService"/> DTO that carries a position.
    /// </summary>
    public readonly record struct OpenLensRange(TextSpan Span);

    public enum OpenLensAnchorKind
    {
        File,
        Namespace,
        Type,
        Method,
        Constructor,
        Property,
        Indexer,
        Event,
        Field,
        Test,
        Other
    }

    /// <summary>
    /// A discoverable location a lens can attach to (doc/technotes/codelens.md §7). Contains no
    /// Roslyn or LSP types - <see cref="AnchorId"/> is opaque to every caller except the anchor
    /// provider that produced it, which is free to derive it from a symbol key, a syntax node
    /// identity, or anything else internal to that backend.
    /// </summary>
    public sealed record OpenLensAnchor(
        string AnchorId,
        DocumentId DocumentId,
        OpenLensRange Range,
        OpenLensAnchorKind Kind,
        string? DisplayName,
        string? SymbolKey,
        long DocumentVersion,
        SymbolOverridability Overridability = SymbolOverridability.None,
        IReadOnlyDictionary<string, string>? Properties = null,
        Guid? ProjectGuid = null,
        bool ShowPlaceholder = false);

    public enum OpenLensSeverity
    {
        Normal,
        Info,
        Warning,
        Error
    }

    public sealed record OpenLensPresentation(
        string Title,
        string? Tooltip = null,
        OpenLensSeverity Severity = OpenLensSeverity.Normal,
        string? IconKey = null);

    public sealed record OpenLensCommand(string CommandId, object? Argument = null);

    /// <summary>
    /// A clickable menu a provider can attach to a lens row instead of a single command (e.g. the
    /// test lens's "Run Test"/"Debug Test" pair, doc/technotes/openlens.md §20 Phase 4). The OpenLens
    /// host owns the editor placement, so it is the host that pops the menu anchored to the lens -
    /// the same decoupling as <see cref="OpenLensCommand"/>: the provider builds the items from its
    /// own AddIn services, and the host never interprets the actions, only invokes the one the user
    /// clicked.
    /// </summary>
    public sealed record OpenLensMenu(IReadOnlyList<OpenLensMenuItem> Items);

    /// <summary>
    /// One menu entry. <see cref="OpenLensMenuItem.IconKey"/> is a <c>PresentationResourceService</c>
    /// icon name (e.g. "Icons.16x16.RunTest") resolved by the host and drawn before
    /// <paramref name="Title"/> in the menu row.
    /// </summary>
    public sealed record OpenLensMenuItem(string Title, Action Action, string? IconKey = null)
    {
        /// <summary>Dimmed text after the title, such as a test's duration.</summary>
        public string? Detail { get; init; }

        public string? Tooltip { get; init; }

        /// <summary>A separator line; its title and action are not used.</summary>
        public bool IsSeparator { get; init; }

        /// <summary>A second action drawn as a small icon button at the end of the row (debug this case).</summary>
        public OpenLensMenuItem? Alternate { get; init; }

        public static OpenLensMenuItem Separator { get; } = new(string.Empty, () => { }) { IsSeparator = true };
    }

    /// <summary>
    /// One provider's contribution to one anchor's row (doc §7). <see cref="IsResolved"/> is false
    /// for a cheap placeholder returned from <see cref="IOpenLensProvider.ProvideAsync"/> before
    /// <see cref="IOpenLensProvider.ResolveAsync"/> has filled in <see cref="Presentation"/> and
    /// <see cref="Command"/> - callers must not treat an unresolved item's title as a real count.
    /// </summary>
    public sealed record OpenLensItem(
        string ProviderId,
        string LensId,
        string AnchorId,
        int Order,
        OpenLensPresentation Presentation,
        OpenLensCommand? Command,
        object? ResolveData,
        bool IsResolved)
    {
        /// <summary>
        /// Whether the item shows anything: a title or an icon. A provider with nothing to say for an anchor (an extension
        /// lens that resolves to no text, such as the Git lens of a file without history) is left out of the row, so it
        /// neither leaves a dangling separator ("2 references |") nor keeps an otherwise empty row.
        /// </summary>
        public bool HasContent => !string.IsNullOrWhiteSpace(Presentation.Title) || Presentation.IconKey != null;

        /// <summary>
        /// Whether the editor draws this item now. An unresolved item's title is only the name of what is being
        /// computed ("references"), so it is not drawn until its value is known; its row is kept for it meanwhile.
        /// </summary>
        public bool HasValueToShow => IsResolved && HasContent;
    }

    /// <summary>
    /// The context a provider or anchor provider is asked to work against - deliberately thin (just
    /// enough to identify the document and call into <see cref="ILanguageService"/>), not a live
    /// editor/WPF reference, so providers stay decoupled from AvalonEdit and from each other
    /// (doc §7, §8).
    ///
    /// <paramref name="ResolveOffset"/> exists because a provider only ever sees line/column
    /// positions (<see cref="OpenLensRange"/>, <see cref="ILanguageService"/> DTOs generally), never
    /// a raw character offset, but the older point-based <see cref="ILanguageService"/> members
    /// (<c>FindReferencesAsync</c>, <c>GetDerivedSymbolsAsync</c>, ...) still take an <c>int
    /// offset</c>. Converting a position to an offset needs the live document buffer, which only
    /// the editor host has - so the host supplies this callback rather than a provider needing a
    /// buffer reference of its own.
    /// </summary>
    public sealed record OpenLensDocumentContext(
        DocumentId DocumentId,
        string FileName,
        long DocumentVersion,
        Func<TextPosition, int> ResolveOffset);
}
