using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenDevelop.Extensibility.Documents
{
	/// <summary>
	/// <c>dotnet new</c> templates the extension ships, declared as a <c>[Contribution]</c> static property: the IDE installs
	/// them into its template engine, so the New File and New Project dialogs list them. Purely declarative, like
	/// <see cref="FileType"/>: none of the extension's code runs for it.
	/// </summary>
	public sealed class Templates
	{
		/// <param name="id">Unique among the IDE's template sources; prefix it with the extension's own name.</param>
		/// <param name="folder">
		/// A folder relative to the extension's add-in folder (where its .addin and assembly are), such as <c>Templates</c>;
		/// each folder below it that holds a <c>.template.config/template.json</c> is one template. Copy it to the output.
		/// </param>
		public Templates(string id, string folder)
		{
			if (string.IsNullOrWhiteSpace(id))
				throw new ArgumentException("Templates need an id.", nameof(id));
			if (string.IsNullOrWhiteSpace(folder) || System.IO.Path.IsPathRooted(folder)
				|| folder.Replace('\\', '/').Split('/').Any(part => part == ".."))
				throw new ArgumentException("Templates need a folder inside the add-in folder, such as \"Templates\": " + folder, nameof(folder));
			Id = id;
			Folder = folder.Replace('\\', '/');
		}

		public string Id { get; }

		/// <summary>The folder, with <c>/</c> separators.</summary>
		public string Folder { get; }
	}

	/// <summary>
	/// A kind of file the extension teaches the IDE about, declared as a <c>[Contribution]</c> static property. It is
	/// purely declarative: the manifest generator turns it into the IDE's file dialog filter, project browser icon and
	/// editor syntax highlighting, so none of the extension's code runs for it.
	/// </summary>
	public sealed class FileType
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="id">Unique among the IDE's file types; prefix it with the extension's own name.</param>
		/// <param name="displayName">Shown in file dialogs, such as "Text Template Files".</param>
		/// <param name="extensions">The file name extensions with their dot, such as ".tt".</param>
		public FileType(string id, string displayName, params string[] extensions)
		{
			if (string.IsNullOrWhiteSpace(id))
				throw new ArgumentException("A file type needs an id.", nameof(id));
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A file type needs a display name.", nameof(displayName));
			if (extensions == null || extensions.Length == 0)
				throw new ArgumentException("A file type needs at least one extension.", nameof(extensions));
			foreach (string extension in extensions)
				if (extension == null || !ExtensionPattern.IsMatch(extension))
					throw new ArgumentException("A file name extension starts with a dot, such as \".tt\": " + extension, nameof(extensions));
			Id = id;
			DisplayName = displayName;
			Extensions = extensions.ToArray();
		}

		public string Id { get; }

		public string DisplayName { get; }

		public IReadOnlyList<string> Extensions { get; }

		/// <summary>The MIME type the file dialogs report, if any.</summary>
		public string? MimeType { get; init; }

		/// <summary>The name of an IDE image resource shown for these files in the project browser, such as <c>Icons.16x16.TextFileIcon</c>.</summary>
		public string? Icon { get; init; }

		/// <summary>The editor's highlighting for these files, if any.</summary>
		public SyntaxHighlighting? SyntaxHighlighting { get; init; }

		/// <summary>
		/// Whether the editor asks a language server for these files' completion and outline. The extension registers the
		/// server itself, with <c>Languages().RegisterLanguageServerAsync</c>; until it does (or when it finds no server
		/// program), the files open with their highlighting only.
		/// </summary>
		public bool UsesLanguageServer { get; init; }

		/// <summary>
		/// With <see cref="UsesLanguageServer"/>: whether the language server's document symbols make the editor's outline.
		/// False for an extension that draws its own outline (with a <c>TextViewExtension</c>).
		/// </summary>
		public bool UsesLanguageServerOutline { get; init; } = true;

		/// <summary>
		/// With <see cref="UsesLanguageServer"/>: the characters, besides letters and <c>_</c>, whose typing asks the
		/// language service for completion. Null: the language-server defaults (<c>&lt; . : =</c>).
		/// </summary>
		public string? CompletionTriggerCharacters { get; init; }

		/// <summary>
		/// Whether the IDE's own Roslyn workspace serves these files (C# and Visual Basic source): its parser, completion and
		/// code actions. The extension registers the language service for the extensions itself.
		/// </summary>
		public bool UsesRoslyn { get; init; }
	}

	/// <summary>
	/// An AvalonEdit highlighting definition (.xshd) embedded in the extension assembly. The IDE loads it only when such a
	/// file is opened. The definition's own name must be <paramref name="Name"/>, and its extensions those of the
	/// <see cref="FileType"/>, in the same order.
	/// </summary>
	/// <param name="Name">The highlighting name, as in the .xshd file.</param>
	/// <param name="Resource">The manifest resource name of the .xshd file.</param>
	public sealed record SyntaxHighlighting(string Name, string Resource);
}
