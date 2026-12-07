using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>How the editor draws a <see cref="TextMarkerTag"/>.</summary>
	public enum TextMarkerKind
	{
		/// <summary>A red squiggle, as for a compiler error.</summary>
		Error,
		/// <summary>A green squiggle.</summary>
		Warning,
		/// <summary>A gray underline, as for a suggestion (solid: LibreWPF cannot yet hit-test a dotted one).</summary>
		Suggestion,
		/// <summary>A background highlight.</summary>
		Highlight,
	}

	/// <summary>
	/// A range of a document the editor marks, as VisualStudio.Extensibility's marker tags: drawn by <see cref="Kind"/>, with
	/// <see cref="ToolTip"/> shown when the mouse rests on it.
	/// </summary>
	public sealed class TextMarkerTag
	{
		public TextMarkerTag(TextRange range, TextMarkerKind kind, string? toolTip = null)
		{
			if (range.Start < 0 || range.Length < 0)
				throw new ArgumentOutOfRangeException(nameof(range), "A tag's range starts at or after 0 and has no negative length.");
			Range = range;
			Kind = kind;
			ToolTip = toolTip;
		}

		public TextRange Range { get; }

		public TextMarkerKind Kind { get; }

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
	/// ITextViewTaggerProvider with marker tags. The IDE asks for the tags of an editor when it opens and again shortly
	/// after each edit, and replaces the previous ones; ranges outside the text are dropped. It runs in process or in the
	/// extension's add-in host. Classification (coloring) tags are not supported.
	/// </summary>
	public abstract class TextViewTaggerProvider : ExtensionPart
	{
		public virtual TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new();

		/// <summary>The tags of the whole document as <paramref name="textView"/> shows it.</summary>
		public abstract Task<IReadOnlyList<TextMarkerTag>> GetTagsAsync(TextViewTaggerTarget textView, CancellationToken cancellationToken);
	}
}
