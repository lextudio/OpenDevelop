using System;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// Reads the TextMate language of an extension's file type (OpenDevelop.Extensibility's FileType.TextMateLanguage): which
	/// files the editor highlights with a grammar of its built-in package.
	/// </summary>
	/// <attribute name="language" use="required">The TextMate language id, such as dockerfile.</attribute>
	/// <attribute name="extensions" use="required">Semicolon-separated file name extensions, with their dot.</attribute>
	/// <attribute name="fileNamePattern" use="optional">A regular expression for more files, matched as in <see cref="TextEditorExtensionDoozer.CanAttach"/>.</attribute>
	/// <usage>Only in /SharpDevelop/ViewContent/TextEditor/TextMateLanguages</usage>
	/// <returns>A <see cref="TextMateLanguageDescriptor"/>.</returns>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public class TextMateLanguageDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args) => new TextMateLanguageDescriptor(args.Codon.Id, args.Codon["language"],
			args.Codon["extensions"].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries), args.Codon.Properties["fileNamePattern"]);
	}

	/// <param name="FileNamePattern">A regular expression over the full path, or empty for none.</param>
	public sealed record TextMateLanguageDescriptor(string Id, string Language, string[] Extensions, string FileNamePattern)
	{
		public const string Path = "/SharpDevelop/ViewContent/TextEditor/TextMateLanguages";
	}
}
