// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.IO;
using System.Linq;

using ICSharpCode.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Describes one VS Code/TextMate grammar package supplied by an AddIn.
	/// </summary>
	public sealed class TextMateGrammarRegistration
	{
		public TextMateGrammarRegistration(string id, string packageDirectory, string languageId, string[] extensions)
		{
			Id = id ?? throw new ArgumentNullException(nameof(id));
			PackageDirectory = packageDirectory;
			LanguageId = languageId ?? throw new ArgumentNullException(nameof(languageId));
			Extensions = extensions ?? throw new ArgumentNullException(nameof(extensions));
		}

		public string Id { get; }
		/// <summary>The package directory, or null when the grammar is one of TextMateSharp's built-in languages.</summary>
		public string PackageDirectory { get; }
		public string LanguageId { get; }
		public string[] Extensions { get; }

		public bool HandlesExtension(string extension)
		{
			return Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
		}
	}

	/// <summary>
	/// Registers an AddIn-local VS Code/TextMate grammar package.
	/// </summary>
	/// <attribute name="id" use="required">A unique grammar registration identifier.</attribute>
	/// <attribute name="path" use="optional">Directory, relative to the declaring .addin file, containing package.json. Omit it to use the built-in TextMateSharp grammar whose language id is given by "language" (for example razor, which embeds HTML, C# and CSS).</attribute>
	/// <attribute name="language" use="required">The language id declared by that package's contributes.languages entry, or the built-in language id when "path" is omitted.</attribute>
	/// <attribute name="extensions" use="required">Semicolon-separated extensions claimed by this package, including the leading dot.</attribute>
	/// <usage>Only in /SharpDevelop/ViewContent/AvalonEdit/TextMateGrammars</usage>
	public sealed class TextMateGrammarDoozer : IDoozer
	{
		public const string Path = "/SharpDevelop/ViewContent/AvalonEdit/TextMateGrammars";

		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			var codon = args.Codon;
			string path = codon.Properties["path"];
			string language = codon.Properties["language"];
			string extensionList = codon.Properties["extensions"];
			if (string.IsNullOrWhiteSpace(codon.Id) || string.IsNullOrWhiteSpace(language) || string.IsNullOrWhiteSpace(extensionList)) {
				LoggingService.Warn($"TextMate grammar registration '{codon.Id ?? "(unnamed)"}' is missing id, language, or extensions and was ignored.");
				return null;
			}
			string directory = string.IsNullOrWhiteSpace(path) ? null : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(args.AddIn.FileName), path);
			string[] extensions = extensionList
				.Split(';')
				.Select(extension => extension.Trim())
				.Where(extension => extension.Length > 0)
				.Select(extension => extension.StartsWith(".", StringComparison.Ordinal) ? extension : "." + extension)
				.ToArray();
			if (extensions.Length == 0)
				return null;

			return new TextMateGrammarRegistration(
				args.AddIn.Name + "." + codon.Id,
				directory,
				language,
				extensions);
		}
	}
}
