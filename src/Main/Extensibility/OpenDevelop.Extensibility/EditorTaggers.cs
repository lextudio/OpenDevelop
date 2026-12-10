using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>A tag a tagger reports on a range of text, as VisualStudio.Extensibility's <c>ITag</c>.</summary>
	public interface ITag
	{
	}

	/// <summary>How the editor draws a <see cref="TextMarkerTag"/>.</summary>
	public readonly struct TextMarkerKind : IEquatable<TextMarkerKind>
	{
		static readonly string[] Names = { "Error", "Warning", "Suggestion", "Highlight", "Classification", "Styled", "CodeLens" };

		// 0 is Error, so a default value is an error marker as the enum this replaces was.
		readonly int kind;

		TextMarkerKind(int kind)
		{
			this.kind = kind;
		}

		/// <summary>A red squiggle, as for a compiler error.</summary>
		public static TextMarkerKind Error => new(0);
		/// <summary>A green squiggle.</summary>
		public static TextMarkerKind Warning => new(1);
		/// <summary>A gray underline, as for a suggestion (solid: LibreWPF cannot yet hit-test a dotted one).</summary>
		public static TextMarkerKind Suggestion => new(2);
		/// <summary>A background highlight.</summary>
		public static TextMarkerKind Highlight => new(3);
		/// <summary>Text colored by its <see cref="TextMarkerTag.Classification"/>, as a syntax highlighter colors it.</summary>
		public static TextMarkerKind Classification => new(4);
		/// <summary>Text drawn in an extension's own <see cref="TextMarkerTag.MarkerStyle"/>.</summary>
		public static TextMarkerKind Styled => new(5);
		/// <summary>Not drawn: a code element (<see cref="TextMarkerTag.CodeLens"/>) the CodeLens providers show lenses on.</summary>
		public static TextMarkerKind CodeLens => new(6);

		/// <summary>The kind named <paramref name="name"/> (its <see cref="ToString"/>, case-insensitive).</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static TextMarkerKind Parse(string name)
		{
			int index = Array.FindIndex(Names, n => string.Equals(n, name?.Trim(), StringComparison.OrdinalIgnoreCase));
			return index >= 0 ? new(index) : throw new ArgumentException("Unknown text marker kind: " + name, nameof(name));
		}

		public bool Equals(TextMarkerKind other) => other.kind == kind;

		public override bool Equals(object? obj) => obj is TextMarkerKind other && Equals(other);

		public override int GetHashCode() => kind;

		public static bool operator ==(TextMarkerKind left, TextMarkerKind right) => left.Equals(right);

		public static bool operator !=(TextMarkerKind left, TextMarkerKind right) => !left.Equals(right);

		/// <summary>The kind's name, as it crosses the process boundary.</summary>
		public override string ToString() => Names[kind];
	}

	/// <summary>
	/// What a piece of text is, for coloring it, as VisualStudio.Extensibility's <c>ClassificationType</c>: a name such as
	/// <c>keyword</c>, compared case-insensitively. The editor colors the known types from its theme, and an extension's
	/// own types as their <see cref="ClassificationTypeConfiguration"/> says; other types are left uncolored.
	/// </summary>
	public readonly struct ClassificationType : IEquatable<ClassificationType>
	{
		ClassificationType(string name)
		{
			this.name = name;
			Configuration = null;
		}

		readonly string? name;

		public string Name => name ?? string.Empty;

		/// <summary>The common types; the editor colors all but operator, text and other.</summary>
		public static class KnownValues
		{
			public static ClassificationType Keyword { get; } = new("keyword");
			public static ClassificationType PreprocessorKeyword { get; } = new("preprocessor keyword");
			public static ClassificationType Comment { get; } = new("comment");
			public static ClassificationType ExcludedCode { get; } = new("excluded code");
			public static ClassificationType StringLiteral { get; } = new("string");
			public static ClassificationType NumberLiteral { get; } = new("number");
			public static ClassificationType Literal { get; } = new("literal");
			public static ClassificationType Operator { get; } = new("operator");
			public static ClassificationType Identifier { get; } = new("identifier");
			public static ClassificationType SymbolDefinition { get; } = new("symbol definition");
			public static ClassificationType SymbolReference { get; } = new("symbol reference");
			public static ClassificationType Type { get; } = new("type");
			public static ClassificationType Text { get; } = new("text");
			public static ClassificationType Other { get; } = new("other");
		}

		/// <summary>
		/// A type of the extension's own: colored as the [Contribution] <see cref="ClassificationTypeConfiguration"/> of that
		/// name says, otherwise left uncolored.
		/// </summary>
		public static ClassificationType Custom(string name) =>
			new ClassificationType(string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A classification name is required.", nameof(name)) : name);

		public static implicit operator ClassificationType(string name) => Custom(name);

		/// <summary>An extension's own type with its style: the editor draws it as <see cref="ClassificationTypeConfiguration.Style"/> says.</summary>
		public static ClassificationType FromConfiguration(ClassificationTypeConfiguration configuration)
			=> new ClassificationType((configuration ?? throw new ArgumentNullException(nameof(configuration))).Name) { Configuration = configuration };

		/// <summary>The configuration of a type made by <see cref="FromConfiguration"/>; otherwise null.</summary>
		internal ClassificationTypeConfiguration? Configuration { get; private init; }

		public bool Equals(ClassificationType other) => string.Equals(other.Name, Name, StringComparison.OrdinalIgnoreCase);

		public override bool Equals(object? obj) => obj is ClassificationType other && Equals(other);

		public static bool operator ==(ClassificationType left, ClassificationType right) => left.Equals(right);

		public static bool operator !=(ClassificationType left, ClassificationType right) => !left.Equals(right);

		public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);

		public override string ToString() => Name;
	}

	/// <summary>
	/// A range of text and what it is, as VisualStudio.Extensibility's <c>ClassificationTag</c>. A tagger returns it as a
	/// <see cref="TextMarkerTag"/> (it converts implicitly), and the editor colors the text.
	/// </summary>
	public readonly struct ClassificationTag : ITag
	{
		public ClassificationTag(TextRange range, ClassificationType type)
		{
			if (range.Start < 0 || range.Length < 0)
				throw new ArgumentOutOfRangeException(nameof(range), "A tag's range starts at or after 0 and has no negative length.");
			Range = range;
			Type = type;
		}

		public TextRange Range { get; }

		public ClassificationType Type { get; }

		public static implicit operator TextMarkerTag(ClassificationTag tag)
			=> new TextMarkerTag(tag.Range, tag.Type);
	}

	/// <summary>
	/// A range of a document the editor marks, as VisualStudio.Extensibility's marker tags: drawn by <see cref="Kind"/>, with
	/// <see cref="ToolTip"/> shown when the mouse rests on it.
	/// </summary>
	public readonly struct TextMarkerTag : ITag
	{
		public TextMarkerTag(TextRange range, TextMarkerKind kind, string? toolTip = null)
		{
			if (range.Start < 0 || range.Length < 0)
				throw new ArgumentOutOfRangeException(nameof(range), "A tag's range starts at or after 0 and has no negative length.");
			if (kind == TextMarkerKind.Classification)
				throw new ArgumentException("A classification tag needs its type: use the ClassificationType constructor.", nameof(kind));
			if (kind == TextMarkerKind.Styled)
				throw new ArgumentException("A styled tag needs its style: use the TextMarkerStyleConfiguration constructor.", nameof(kind));
			if (kind == TextMarkerKind.CodeLens)
				throw new ArgumentException("A CodeLens tag needs its element: use the CodeLensTag constructor.", nameof(kind));
			Range = range;
			Kind = kind;
			ToolTip = toolTip;
		}

		/// <summary>A tag that colors its text as <paramref name="classification"/>.</summary>
		public TextMarkerTag(TextRange range, ClassificationType classification, string? toolTip = null)
		{
			if (range.Start < 0 || range.Length < 0)
				throw new ArgumentOutOfRangeException(nameof(range), "A tag's range starts at or after 0 and has no negative length.");
			Range = range;
			Kind = TextMarkerKind.Classification;
			Classification = classification.Name;
			// A type named without its configuration takes the one an extension contributed under that name.
			ClassificationTypeConfiguration? configuration = classification.Configuration ?? ClassificationTypeConfiguration.Find(classification.Name);
			ClassificationStyle = configuration?.Style;
			BaseClassification = configuration is { ParentClassifications: { Length: > 0 } parents } ? parents[0].Name : null;
			ToolTip = toolTip;
		}

		/// <summary>A tag that draws its text in an extension's own <paramref name="style"/> (VS's custom TextMarkerType).</summary>
		public TextMarkerTag(TextRange range, TextMarkerStyleConfiguration style, string? toolTip = null)
		{
			if (range.Start < 0 || range.Length < 0)
				throw new ArgumentOutOfRangeException(nameof(range), "A tag's range starts at or after 0 and has no negative length.");
			Range = range;
			Kind = TextMarkerKind.Styled;
			MarkerStyle = style ?? throw new ArgumentNullException(nameof(style));
			ToolTip = toolTip;
		}

		/// <summary>A code element at <paramref name="range"/> for CodeLens providers (VS's CodeLensTag); the text is not marked.</summary>
		public TextMarkerTag(TextRange range, CodeLensTag codeLens)
		{
			if (range.Start < 0 || range.Length < 0)
				throw new ArgumentOutOfRangeException(nameof(range), "A tag's range starts at or after 0 and has no negative length.");
			Range = range;
			Kind = TextMarkerKind.CodeLens;
			CodeLens = codeLens;
		}

		/// <summary>The marked text; <c>with { Range = ... }</c> moves the tag and keeps the rest.</summary>
		public TextRange Range {
			get => range;
			init => range = value.Start < 0 || value.Length < 0
				? throw new ArgumentOutOfRangeException(nameof(value), "A tag's range starts at or after 0 and has no negative length.")
				: value;
		}

		readonly TextRange range;

		/// <summary>
		/// How <see cref="Range"/> follows edits made after the text the tagger was given (VS's TrackingTextRange.TrackingMode):
		/// tags of a text the user has changed since are moved to the current text instead of dropped.
		/// </summary>
		public TextRangeTrackingMode TrackingMode { get; init; }

		public TextMarkerKind Kind { get; }

		/// <summary>For a <see cref="TextMarkerKind.CodeLens"/> tag, its code element; otherwise null.</summary>
		public CodeLensTag? CodeLens { get; }

		/// <summary>For a <see cref="TextMarkerKind.Styled"/> tag, its style; otherwise null.</summary>
		public TextMarkerStyleConfiguration? MarkerStyle { get; }

		/// <summary>For a <see cref="TextMarkerKind.Classification"/> tag, its classification type's name; otherwise null.</summary>
		public string? Classification { get; }

		/// <summary>The style of an extension's own classification type (<see cref="ClassificationType.FromConfiguration"/>); otherwise null.</summary>
		public ClassificationStyle? ClassificationStyle { get; }

		/// <summary>The first parent classification of an extension's own type, drawn where its style has no colors; otherwise null.</summary>
		public string? BaseClassification { get; }

		public string? ToolTip { get; }
	}

	/// <summary>Describes a <see cref="TextViewTaggerProvider"/>; read at build time from an uninitialized instance.</summary>
	public sealed class TextViewTaggerProviderConfiguration
	{
		/// <summary>The documents whose editors it tags, as a text view extension's; none for every document.</summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();
	}

	/// <summary>The editor being tagged: its document's path and current text.</summary>
	public sealed class TextViewTaggerTarget
	{
		public TextViewTaggerTarget(string filePath, string text)
		{
			FilePath = filePath ?? string.Empty;
			Text = text ?? string.Empty;
		}

		public string FilePath { get; }

		public string Text { get; }
	}

	/// <summary>
	/// Marks ranges of the documents it applies to ([Contribution]), as VisualStudio.Extensibility's
	/// ITextViewTaggerProvider with marker tags. Override one of two methods: <see cref="CreateTaggerAsync"/> for a tagger
	/// that lives as long as the editor and looks only at what was edited, as in VS, or the simpler
	/// <see cref="GetTagsAsync"/>, which the IDE asks for all tags when the editor opens and again shortly after each edit,
	/// replacing the previous ones. Either way, tags of a text edited meanwhile are moved to the current text as
	/// their <see cref="TextMarkerTag.TrackingMode"/> says, as VS tracks its TrackingTextRange, and ranges outside the
	/// text are dropped. It runs in process or in the extension's add-in host.
	/// </summary>
	public abstract class TextViewTaggerProvider : ExtensionPart
	{
		public virtual TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new();

		/// <summary>The tags of the whole document as <paramref name="textView"/> shows it; not called when <see cref="CreateTaggerAsync"/> is overridden.</summary>
		public virtual Task<IReadOnlyList<TextMarkerTag>> GetTagsAsync(TextViewTaggerTarget textView, CancellationToken cancellationToken)
			=> throw new NotImplementedException(GetType() + " overrides neither GetTagsAsync nor CreateTaggerAsync.");

		/// <summary>A new tagger for the editor just opened, which shows <paramref name="textView"/>; disposed when the editor closes.</summary>
		public virtual Task<TextViewTagger> CreateTaggerAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
			=> throw new NotImplementedException(GetType() + " does not override CreateTaggerAsync.");
	}
}
