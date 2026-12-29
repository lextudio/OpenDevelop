// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.IO;
using System.Collections.Generic;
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

		/// <summary>A regular expression for more files, matched over the full path; null for none.</summary>
		public string FileNamePattern { get; init; }

		public bool HandlesExtension(string extension)
		{
			return Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
		}
	}

	/// <summary>
	/// Grammars another extension registers with the editor: an in-process extension contributes an implementation with
	/// <c>HostContribution.ContractImplementation(typeof(ITextMateGrammarProvider), ...)</c>. The editor asks its own
	/// grammars first, then each provider's, and the first registration to claim an extension wins it.
	/// </summary>
	public interface ITextMateGrammarProvider
	{
		/// <summary>The provider's registrations; a package directory is an absolute path, or null for a grammar of
		/// TextMateSharp's built-in package.</summary>
		IEnumerable<TextMateGrammarRegistration> Grammars { get; }
	}

	/// <summary>
	/// The TextMate grammars the editor registers: the extension's own list (it was the AddIn tree path
	/// /SharpDevelop/ViewContent/AvalonEdit/TextMateGrammars, which no other add-in extended).
	/// </summary>
	static class TextMateGrammarRegistrations
	{
		/// <summary>The registrations, in priority order: the first one to claim an extension wins it.</summary>
		public static TextMateGrammarRegistration[] Create()
		{
			var providers = ICSharpCode.SharpDevelop.SD.AddInTree.BuildItems<ITextMateGrammarProvider>(
				OpenDevelop.Extensibility.HostContribution.ContractImplementationsPath(typeof(ITextMateGrammarProvider)), null, false);
			return Own().Concat(providers.SelectMany(provider => provider.Grammars ?? Enumerable.Empty<TextMateGrammarRegistration>()))
				.Where(registration => registration != null)
				.Concat(FileTypes()).Concat(Common()).ToArray();
		}

		// The built-in grammars other extensions claim for their file types (FileType.TextMateLanguage).
		static IEnumerable<TextMateGrammarRegistration> FileTypes()
			=> ICSharpCode.SharpDevelop.SD.AddInTree.BuildItems<ICSharpCode.SharpDevelop.Editor.TextMateLanguageDescriptor>(
				ICSharpCode.SharpDevelop.Editor.TextMateLanguageDescriptor.Path, null, false)
				.Select(type => new TextMateGrammarRegistration(type.Id, null, type.Language, type.Extensions) {
					FileNamePattern = string.IsNullOrEmpty(type.FileNamePattern) ? null : type.FileNamePattern });

		/// <summary>Files of nearly every project that no extension has to claim: they come last, so one that does claim them wins.</summary>
		internal static TextMateGrammarRegistration[] Common() => new[] {
			Make("Json", null, "json", ".json;.webmanifest;.geojson"),
			Make("JsonWithComments", null, "jsonc", ".jsonc"),
			Make("Yaml", null, "yaml", ".yml;.yaml"),
			Make("Markdown", null, "markdown", ".md;.markdown"),
			Make("Ini", null, "ini", ".ini"),
			Make("Properties", null, "properties", ".editorconfig;.gitattributes;.gitconfig;.gitmodules;.properties;.conf"),
			Make("Ignore", null, "ignore", ".gitignore;.dockerignore"),
			Make("Diff", null, "diff", ".diff;.patch"),
			Make("PowerShell", null, "powershell", ".ps1;.psm1;.psd1"),
			Make("ShellScript", null, "shellscript", ".sh;.bash;.zsh"),
			Make("Batch", null, "bat", ".bat;.cmd"),
			Make("Sql", null, "sql", ".sql"),
			Make("Python", null, "python", ".py;.pyw;.pyi"),
			Make("C", null, "c", ".c"),
			Make("Cpp", null, "cpp", ".cpp;.cc;.cxx;.h;.hpp;.hh;.hxx;.inl"),
			Make("Java", null, "java", ".java"),
			Make("Php", null, "php", ".php"),
			Make("Latex", null, "latex", ".tex"),
			Make("CSharpScript", null, "csharp", ".csx"),
			Make("JavaScriptModule", null, "javascript", ".mjs;.cjs"),
			Make("TypeScriptModule", null, "typescript", ".mts;.cts"),
			Make("MoreXml", BundledDirectory("Xml"), "xml", ".props;.slnx;.fsproj;.vcxproj;.filters;.resx;.svg;.axaml;.user;.pubxml;.ruleset;.runsettings;.vsixmanifest;.xlf;.xliff"),
		};

		static TextMateGrammarRegistration[] Own()
		{
			TextMateGrammarRegistration Builtin(string id, string language, string extensions) => Make(id, null, language, extensions);
			TextMateGrammarRegistration Bundled(string id, string folder, string language, string extensions)
				=> Make(id, BundledDirectory(folder), language, extensions);
			return new[] {
				// TextMateSharp's built-in razor grammar nests HTML, CSS and C# by injection.
				Builtin("Razor", "razor", ".razor;.cshtml"),
				// Languages from TextMateSharp's built-in package: its language ids (contributes.languages) and the
				// extensions the XSHD mode each replaced claimed. An extension without a registration is not colored.
				Builtin("CSharp", "csharp", ".cs;.cstemp"),
				Builtin("TypeScript", "typescript", ".ts"),
				Builtin("TypeScriptReact", "typescriptreact", ".tsx"),
				Builtin("JavaScript", "javascript", ".js"),
				Builtin("JavaScriptReact", "javascriptreact", ".jsx"),
				Builtin("Css", "css", ".css"),
				Builtin("Scss", "scss", ".scss"),
				Builtin("Less", "less", ".less"),
				Builtin("FSharp", "fsharp", ".fs;.fsi;.fsx"),
				Builtin("Html", "html", ".htm;.html"),
				// TextMateSharp's XML grammar leaves the text of a comment without a scope; this copy names it.
				Bundled("Xsl", "Xml", "xsl", ".xsl;.xslt"),
				// GTK .ui files are XML.
				Bundled("Xml", "Xml", "xml", ".xml;.xsd;.manifest;.config;.addin;.xshd;.wxs;.wxi;.wxl;.proj;.csproj;.vbproj;.ilproj;.booproj;.build;.xfrm;.targets;.xaml;.xpt;.xft;.map;.wsdl;.disco;.ps1xml;.nuspec;.ui"),
				Builtin("X86Asm", "x86asm", ".asm;.s"),
				// Not in TextMateSharp's built-in package: MIT grammars bundled under Resources/TextMate (a folder taken
				// from upstream carries its LICENSE and URL in package.json; IL, T4 and VB were written for OpenDevelop).
				Bundled("Po", "Po", "po", ".po;.pot;.potx"),
				Bundled("Blueprint", "Blueprint", "blueprint", ".blp"),
				Bundled("IL", "IL", "il", ".il"),
				Bundled("T4", "T4", "t4", ".tt;.t4;.ttinclude"),
				Bundled("VB", "VB", "vb", ".vb"),
				Bundled("IntegrationFixture", "IntegrationFixture", "opendevelop-textmate-integration", ".odtm"),
				Bundled("IntegrationFixtureMalformed", "IntegrationFixtureMalformed", "opendevelop-textmate-malformed", ".odtmbad"),
				Bundled("IntegrationFixtureXshd", "IntegrationFixture", "opendevelop-textmate-integration", ".patch"),
			};
		}

		static string BundledDirectory(string folder)
			=> Path.Combine(Path.GetDirectoryName(typeof(TextMateGrammarRegistrations).Assembly.Location), "Resources", "TextMate", folder);

		// The ids keep the add-in name prefix the doozer gave them ("AvalonEdit AddIn.CSharp"); TextMateGrammarService
		// recognises the test grammars by ".IntegrationFixture".
		static TextMateGrammarRegistration Make(string id, string directory, string language, string extensionList)
			=> new TextMateGrammarRegistration("AvalonEdit AddIn." + id, directory, language,
				extensionList.Split(';').Select(extension => extension.Trim()).Where(extension => extension.Length > 0).ToArray());
	}
}
