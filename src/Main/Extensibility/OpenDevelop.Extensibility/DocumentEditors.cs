using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Documents
{
	/// <summary>Describes a <see cref="DocumentEditor"/>; read at build time from an uninitialized instance.</summary>
	public sealed class DocumentEditorConfiguration
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="displayName">The editor's name, shown in Open With.</param>
		/// <param name="extensions">The file name extensions it opens, with their dot, such as ".settings".</param>
		public DocumentEditorConfiguration(string displayName, params string[] extensions)
		{
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A document editor needs a display name.", nameof(displayName));
			if (extensions == null || extensions.Length == 0 || extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A document editor needs file name extensions that start with a dot, such as \".settings\".", nameof(extensions));
			DisplayName = displayName;
			Extensions = extensions.ToArray();
		}

		public string DisplayName { get; }

		public IReadOnlyList<string> Extensions { get; }

		/// <summary>
		/// When set, the editor is not the file's editor but an extra view of it: a tab named <see cref="DisplayName"/>
		/// beside the file's own editor (as the designers are), sharing its document. Switching tabs hands the current
		/// text to the other view.
		/// </summary>
		public bool Secondary { get; init; }

		/// <summary>
		/// A regular expression the file's name must match, in place of the one built from <see cref="Extensions"/>, for
		/// an editor that wants only some of those files (such as culture resource files, <c>Form1.fr.resx</c>). It must
		/// still match only names that end with one of <see cref="Extensions"/>.
		/// </summary>
		public string? FileNamePattern {
			get => fileNamePattern;
			init {
				if (value != null)
					_ = new Regex(value, RegexOptions.CultureInvariant); // throws on a bad pattern
				fileNamePattern = value;
			}
		}

		string? fileNamePattern;
	}

	/// <summary>
	/// An editor for a kind of text file ([Contribution]): the IDE opens such files in it, in the document area, instead
	/// of the text editor (the text editor stays available under Open With), or, for a
	/// <see cref="DocumentEditorConfiguration.Secondary"/> editor, beside it as another tab. Like a tool window it returns a
	/// <see cref="RemoteUserControl"/>, whose data context must be a <see cref="TextDocumentModel"/>: the IDE reads and
	/// writes the file and keeps the model's <see cref="TextDocumentModel.Text"/> in step with it, so the editor only
	/// parses that text and writes it back when the user edits. The file is dirty while the text differs from what was
	/// last loaded or saved.
	/// </summary>
	public abstract class DocumentEditor : ToolWindow
	{
		public abstract DocumentEditorConfiguration DocumentEditorConfiguration { get; }

		/// <summary>A document editor is shown only for a file, in the document area.</summary>
		public sealed override ToolWindowConfiguration ToolWindowConfiguration => new(DocumentEditorConfiguration.DisplayName) {
			Placement = ToolWindowPlacement.Document,
		};
	}

	/// <summary>
	/// The data context of a <see cref="DocumentEditor"/>'s content. The IDE sets <see cref="FilePath"/> and
	/// <see cref="Text"/> when the file is opened, loaded again or renamed, and saves <see cref="Text"/>; the editor
	/// sets <see cref="Text"/> when the user changes the document. After each save the IDE sets <see cref="SaveStamp"/>,
	/// which raises <see cref="Saved"/>: the place to update other files the document drives. Derive from it to add the
	/// editor's own properties.
	/// </summary>
	public class TextDocumentModel : NotifyPropertyChangedObject
	{
		string filePath = string.Empty;
		string text = string.Empty;
		string saveStamp = string.Empty;

		/// <summary>The file's full path.</summary>
		public string FilePath {
			get => filePath;
			set => SetProperty(ref filePath, value ?? string.Empty);
		}

		/// <summary>The document's text.</summary>
		public string Text {
			get => text;
			set => SetProperty(ref text, value ?? string.Empty);
		}

		/// <summary>
		/// Set by the IDE, to a new value, each time it has written <see cref="Text"/> to the file; raises <see cref="Saved"/>.
		/// The file may still be being written when it is raised: use <see cref="Text"/>, not the file.
		/// </summary>
		public string SaveStamp {
			get => saveStamp;
			set {
				if (SetProperty(ref saveStamp, value ?? string.Empty) && saveStamp.Length > 0)
					Saved?.Invoke(this, EventArgs.Empty);
			}
		}

		/// <summary>Raised after the IDE saved the document (see <see cref="SaveStamp"/>).</summary>
		public event EventHandler? Saved;
	}
}
