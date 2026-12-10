using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>Where a text view margin sits, as VisualStudio.Extensibility's <c>ContainerMarginPlacement</c>.</summary>
	public readonly struct TextViewMarginContainer : IEquatable<TextViewMarginContainer>
	{
		static readonly string[] Names = { "Left", "Right", "Top", "Bottom", "BottomRightCorner" };

		// 0 is Left, so a default value is the left container as the enum this replaces was.
		readonly int kind;

		TextViewMarginContainer(int kind)
		{
			this.kind = kind;
		}

		/// <summary>Left of the text, beside the line numbers and the other left margins.</summary>
		public static TextViewMarginContainer Left => new(0);

		/// <summary>Right of the text and its vertical scroll bar.</summary>
		public static TextViewMarginContainer Right => new(1);

		/// <summary>Above the text, across the editor.</summary>
		public static TextViewMarginContainer Top => new(2);

		/// <summary>Below the text and its horizontal scroll bar, left of the bottom-right corner.</summary>
		public static TextViewMarginContainer Bottom => new(3);

		/// <summary>The bottom-right corner below the vertical scroll bar, where VS's WordCountMargin sample sits.</summary>
		public static TextViewMarginContainer BottomRightCorner => new(4);

		/// <summary>The container named <paramref name="name"/> (its <see cref="ToString"/>, case-insensitive).</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static TextViewMarginContainer Parse(string name)
		{
			int index = Array.FindIndex(Names, n => string.Equals(n, name?.Trim(), StringComparison.OrdinalIgnoreCase));
			return index >= 0 ? new(index) : throw new ArgumentException("Unknown margin container: " + name, nameof(name));
		}

		public bool Equals(TextViewMarginContainer other) => other.kind == kind;

		public override bool Equals(object? obj) => obj is TextViewMarginContainer other && Equals(other);

		public override int GetHashCode() => kind;

		public static bool operator ==(TextViewMarginContainer left, TextViewMarginContainer right) => left.Equals(right);

		public static bool operator !=(TextViewMarginContainer left, TextViewMarginContainer right) => !left.Equals(right);

		/// <summary>The container's name, as the add-in manifest's <c>margin</c> attribute holds it.</summary>
		public override string ToString() => Names[kind];
	}

	/// <summary>
	/// Describes a <see cref="TextViewMarginProvider"/>; read at build time from an uninitialized instance. Mirrors
	/// VisualStudio.Extensibility's TextViewMarginProviderConfiguration.
	/// </summary>
	public sealed class TextViewMarginProviderConfiguration
	{
		/// <summary>A margin in the left container.</summary>
		public TextViewMarginProviderConfiguration()
		{
		}

		/// <summary>A margin in <paramref name="marginContainer"/>, as VisualStudio.Extensibility's constructor.</summary>
		public TextViewMarginProviderConfiguration(TextViewMarginContainer marginContainer)
		{
			MarginContainer = marginContainer;
		}

		public TextViewMarginContainer MarginContainer { get; init; } = TextViewMarginContainer.Left;

		/// <summary>The documents whose editors get the margin, as a text view extension's; none for every document.</summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();

		/// <summary>Margins of the same container this one is placed before (nearer the text's start edge, VS's Before).</summary>
		public IReadOnlyList<MarginPlacement> Before { get; init; } = Array.Empty<MarginPlacement>();

		/// <summary>Margins of the same container this one is placed after (VS's After).</summary>
		public IReadOnlyList<MarginPlacement> After { get; init; } = Array.Empty<MarginPlacement>();

		/// <summary>The margin's size along its container, as VS's grid cell: its width (margins of a container sit side
		/// by side, Top and Bottom ones left to right), in device-independent pixels when <see cref="GridUnitType"/> is
		/// <see cref="TextViewMarginGridUnitType.Pixel"/>, its weight when it is <see cref="TextViewMarginGridUnitType.Star"/>.</summary>
		public double GridCellLength { get; init; } = 1.0;

		/// <summary>How <see cref="GridCellLength"/> is read (VS's GridUnitType). Star margins of the Top and Bottom
		/// containers share the width their other margins leave; in the side containers a Star margin sizes to its content.</summary>
		public TextViewMarginGridUnitType GridUnitType { get; init; } = TextViewMarginGridUnitType.Auto;
	}

	/// <summary>How a margin's <see cref="TextViewMarginProviderConfiguration.GridCellLength"/> is read (VS's TextViewMarginGridUnitType).</summary>
	public enum TextViewMarginGridUnitType
	{
		/// <summary>Sized to its content.</summary>
		Auto,

		/// <summary>A fixed size in device-independent pixels.</summary>
		Pixel,

		/// <summary>A share of the remaining space (Top and Bottom containers); elsewhere sized to its content.</summary>
		Star,
	}

	/// <summary>
	/// Names another margin to order a margin against (VS's MarginPlacement): an extension margin of the same container,
	/// or one of the editor's own margins (<see cref="KnownValues"/>). OpenDevelop's code editor has
	/// <see cref="KnownValues.Glyph"/>, <see cref="KnownValues.LineNumber"/> and <see cref="KnownValues.Outlining"/> in
	/// the left container; its scroll bars are inside the editor, so the other containers hold extension margins only.
	/// A name that matches no margin of the same container is ignored.
	/// </summary>
	public readonly struct MarginPlacement : IEquatable<MarginPlacement>
	{
		MarginPlacement(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));

		/// <summary>The margin's name: its provider's full type name for an extension margin.</summary>
		public string Name { get; }

		/// <summary>A margin by name.</summary>
		public static MarginPlacement Custom(string name) => new(name);

		/// <summary>The margin of the provider <typeparamref name="T"/>.</summary>
		public static MarginPlacement FromTextViewMarginProvider<T>() where T : TextViewMarginProvider => new(typeof(T).FullName!);

		public static implicit operator MarginPlacement(string name) => new(name);

		public static implicit operator string(MarginPlacement placement) => placement.Name;

		public bool Equals(MarginPlacement other) => Name == other.Name;

		public override bool Equals(object? obj) => obj is MarginPlacement other && Equals(other);

		public override int GetHashCode() => Name?.GetHashCode() ?? 0;

		public override string ToString() => Name;

		/// <summary>The names of the editor's own margins, as VS's PredefinedMarginNames.</summary>
		public static class KnownValues
		{
			/// <summary>The folding margin (left container).</summary>
			public static MarginPlacement Outlining => new("Outlining");

			/// <summary>The line number margin (left container).</summary>
			public static MarginPlacement LineNumber => new("LineNumber");

			/// <summary>VS's HorizontalScrollBar margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement HorizontalScrollBar => new("HorizontalScrollBar");

			/// <summary>VS's VerticalScrollBar margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement VerticalScrollBar => new("VerticalScrollBar");

			/// <summary>VS's Spacer margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement Spacer => new("Spacer");

			/// <summary>The icon bar with breakpoints and bookmarks (left container).</summary>
			public static MarginPlacement Glyph => new("Glyph");

			/// <summary>VS's Suggestion margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement Suggestion => new("Suggestion");

			/// <summary>VS's ZoomControl margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement ZoomControl => new("ZoomControl");

			/// <summary>VS's OverviewChangeTracking margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement OverviewChangeTracking => new("OverviewChangeTracking");

			/// <summary>VS's OverviewMark margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement OverviewMark => new("OverviewMark");

			/// <summary>VS's OverviewError margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement OverviewError => new("OverviewError");

			/// <summary>VS's OverviewSourceImage margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement OverviewSourceImage => new("OverviewSourceImage");

			/// <summary>VS's FileHealthIndicator margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement FileHealthIndicator => new("FileHealthIndicator");

			/// <summary>VS's RowMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement RowMargin => new("RowMargin");

			/// <summary>VS's ChrMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement ChrMargin => new("ChrMargin");

			/// <summary>VS's ColMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement ColMargin => new("ColMargin");

			/// <summary>VS's SelectionStateMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement SelectionStateMargin => new("SelectionStateMargin");

			/// <summary>VS's InsertModeMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement InsertModeMargin => new("InsertModeMargin");

			/// <summary>VS's LineEndingMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement LineEndingMargin => new("LineEndingMargin");

			/// <summary>VS's IndentationCharacterMargin margin; OpenDevelop's code editor has none.</summary>
			public static MarginPlacement IndentationCharacterMargin => new("IndentationCharacterMargin");
		}
	}

	/// <summary>The editor a margin is created for.</summary>
	public sealed class TextViewMarginTarget
	{
		public TextViewMarginTarget(string filePath)
		{
			FilePath = filePath ?? string.Empty;
		}

		/// <summary>The full path of the document the editor shows.</summary>
		public string FilePath { get; }
	}

	/// <summary>
	/// A margin of the text editor an extension contributes ([Contribution]): each editor of a matching document gets one,
	/// rendered from the <see cref="RemoteUserControl"/> it creates and disposed with the editor. Mirrors
	/// VisualStudio.Extensibility's ITextViewMarginProvider; it runs in process or in the extension's add-in host.
	/// </summary>
	public abstract class TextViewMarginProvider : ExtensionPart
	{
		public abstract TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration { get; }

		/// <summary>The content of the margin of one editor.</summary>
		public abstract Task<RemoteUserControl> CreateVisualElementAsync(TextViewMarginTarget textView, CancellationToken cancellationToken);
	}
}
