using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Documents
{
	/// <summary>Describes a <see cref="DocumentEditor"/>; read at build time from an uninitialized instance.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DocumentEditorConfiguration
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <summary>In place of an extension: every file, for a secondary editor or one that is not the default (<see cref="IsDefault"/>).</summary>
		public const string AnyFile = ".*";

		/// <param name="displayName">The editor's name, shown in Open With.</param>
		/// <param name="extensions">The file name extensions it opens, with their dot, such as ".settings".</param>
		public DocumentEditorConfiguration(string displayName, params string[] extensions)
		{
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A document editor needs a display name.", nameof(displayName));
			if (extensions == null || extensions.Length == 0 || extensions.Any(e => e == null || e != AnyFile && !ExtensionPattern.IsMatch(e)))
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
		public bool Secondary {
			get => secondary;
			init {
				if (value && (binary || readsFile))
					throw new ArgumentException("A binary document editor, or one that reads its file itself, cannot be a secondary one.", nameof(Secondary));
				secondary = value;
			}
		}

		bool secondary;

		/// <summary>
		/// Whether files open in the editor by default (the initial value). Otherwise it is offered under Open With, where
		/// the user may make it the default, and opens by itself only what no other editor can show. Has no meaning for a
		/// <see cref="Secondary"/> editor.
		/// </summary>
		public bool IsDefault { get; init; } = true;

		/// <summary>
		/// A regular expression the file's name must match, in place of the one built from <see cref="Extensions"/>, for
		/// an editor that wants only some of those files (such as culture resource files, <c>Form1.fr.resx</c>). It must
		/// match only names that end with one of <see cref="Extensions"/>, except for an editor that
		/// <see cref="ReadsFile"/> (which may also open, say, a Linux <c>core</c> file).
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

		/// <summary>
		/// When set, the file is binary (an icon, an image): the model's <see cref="TextDocumentModel.Text"/> carries the
		/// file's bytes as base64, and the IDE writes back what the editor puts there decoded. Use
		/// <see cref="BinaryDocumentModel"/>. A binary editor cannot be <see cref="Secondary"/>: the file's own editor
		/// shares text, not bytes.
		/// </summary>
		public bool Binary {
			get => binary;
			init {
				if (value && (Secondary || readsFile || usesStreams))
					throw new ArgumentException("A binary document editor cannot be a secondary one, or read its file or streams itself.", nameof(Binary));
				binary = value;
			}
		}

		bool binary;

		/// <summary>
		/// When set, the editor reads the file itself, from <see cref="TextDocumentModel.FilePath"/>, and never changes it:
		/// the IDE does not load the file (it may be too large for that) and never makes it dirty or saves it, and the
		/// model's <see cref="TextDocumentModel.Text"/> stays empty. Such an editor is a viewer (captures, dumps, images)
		/// and cannot be <see cref="Secondary"/> or <see cref="Binary"/>.
		/// </summary>
		public bool ReadsFile {
			get => readsFile;
			init {
				if (value && (Secondary || Binary || usesStreams))
					throw new ArgumentException("A document editor that reads its file itself cannot be a secondary or binary one, or use streams.", nameof(ReadsFile));
				readsFile = value;
			}
		}

		bool readsFile;

		/// <summary>
		/// When set, the editor has no <see cref="TextDocumentModel"/>: its content is a WPF control, in a
		/// <c>WpfControlWrapper</c>, which implements the IDE's
		/// <c>ICSharpCode.SharpDevelop.Extensibility.IDocumentStreamControl</c> and so reads and writes the document as a
		/// stream, for an editor that keeps the document in its own form. The IDE still owns the file: it gives the control
		/// the current content (also when the user switches from another view of the file), tracks whether it is dirty, and
		/// saves it. Needs an extension with <c>RequiresInProcessHosting</c>.
		/// </summary>
		public bool UsesStreams {
			get => usesStreams;
			init {
				if (value && (Binary || readsFile))
					throw new ArgumentException("A document editor that uses streams cannot be a binary one, or read its file itself.", nameof(UsesStreams));
				usesStreams = value;
			}
		}

		bool usesStreams;
	}

	/// <summary>
	/// An editor for a kind of text file ([Contribution]): the IDE opens such files in it, in the document area, instead
	/// of the text editor (the text editor stays available under Open With), or, for a
	/// <see cref="DocumentEditorConfiguration.Secondary"/> editor, beside it as another tab. Like a tool window it returns a
	/// <see cref="RemoteUserControl"/>, whose data context must be a <see cref="TextDocumentModel"/>: the IDE reads and
	/// writes the file and keeps the model's <see cref="TextDocumentModel.Text"/> in step with it, so the editor only
	/// parses that text and writes it back when the user edits. The file is dirty while the text differs from what was
	/// last loaded or saved. An in-process editor may show a WPF control of its own instead
	/// (<see cref="DocumentEditorConfiguration.UsesStreams"/>).
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class DocumentEditor : ToolWindow
	{
		public abstract DocumentEditorConfiguration DocumentEditorConfiguration { get; }

		/// <summary>A document editor is shown only for a file, in the document area.</summary>
		public sealed override ToolWindowConfiguration ToolWindowConfiguration => new(DocumentEditorConfiguration.DisplayName) {
			Placement = ToolWindowPlacement.DocumentWell,
		};
	}

	/// <summary>
	/// The data context of a <see cref="DocumentEditor"/>'s content. The IDE sets <see cref="FilePath"/> and
	/// <see cref="Text"/> when the file is opened, loaded again or renamed, and saves <see cref="Text"/>; the editor
	/// sets <see cref="Text"/> when the user changes the document. After each save the IDE sets <see cref="SaveStamp"/>,
	/// which raises <see cref="Saved"/>: the place to update other files the document drives. Derive from it to add the
	/// editor's own properties.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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

	/// <summary>The data context of a <see cref="DocumentEditorConfiguration.Binary"/> editor: the file's bytes over the base64 <see cref="TextDocumentModel.Text"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public class BinaryDocumentModel : TextDocumentModel
	{
		// Methods, not a property: the model's properties are what the IDE mirrors.

		/// <summary>The file's content.</summary>
		public byte[] GetBytes() => Text.Length == 0 ? [] : Convert.FromBase64String(Text);

		/// <summary>Replaces the file's content, which marks the file changed.</summary>
		public void SetBytes(byte[] bytes) => Text = Convert.ToBase64String(bytes ?? []);
	}
}
