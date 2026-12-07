using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>Where a text view margin sits, as VisualStudio.Extensibility's <c>ContainerMarginPlacement</c>.</summary>
	public enum TextViewMarginContainer
	{
		/// <summary>Left of the text, beside the line numbers and the other left margins.</summary>
		Left,

		/// <summary>Right of the text and its vertical scroll bar.</summary>
		Right,

		/// <summary>Above the text, across the editor.</summary>
		Top,

		/// <summary>Below the text and its horizontal scroll bar, left of the bottom-right corner.</summary>
		Bottom,

		/// <summary>The bottom-right corner below the vertical scroll bar, where VS's WordCountMargin sample sits.</summary>
		BottomRightCorner,
	}

	/// <summary>
	/// Describes a <see cref="TextViewMarginProvider"/>; read at build time from an uninitialized instance. Mirrors
	/// VisualStudio.Extensibility's TextViewMarginProviderConfiguration.
	/// </summary>
	public sealed class TextViewMarginProviderConfiguration
	{
		public TextViewMarginContainer MarginContainer { get; init; } = TextViewMarginContainer.Left;

		/// <summary>The documents whose editors get the margin, as a text view extension's; none for every document.</summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();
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
