// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using TextMateSharp.Grammars;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>Reads the comment signs from the language configuration that comes with the TextMate grammar of a file.</summary>
	sealed class TextMateCommentSyntax : ICommentSyntaxService
	{
		static readonly Dictionary<string, CommentSyntax> known = new Dictionary<string, CommentSyntax>();

		readonly Func<string> getFileName;

		public TextMateCommentSyntax(Func<string> getFileName)
		{
			this.getFileName = getFileName;
		}

		public CommentSyntax GetCommentSyntax()
		{
			string fileName = getFileName();
			var registration = string.IsNullOrEmpty(fileName) ? null : TextMateGrammarService.FindRegistration(fileName);
			if (registration == null)
				return null;
			if (!known.TryGetValue(registration.Id, out var syntax)) {
				try {
					syntax = FromPackage(registration.PackageDirectory, registration.LanguageId) ?? FromBuiltIn(registration.LanguageId);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
					AddInLog.Log.Warn($"The comment signs of '{registration.Id}' could not be read: {ex.Message}");
				}
				known.Add(registration.Id, syntax);
			}
			return syntax;
		}

		internal static CommentSyntax FromPackage(string directory, string languageId)
		{
			if (directory == null)
				return null;
			using var package = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "package.json")));
			if (!package.RootElement.TryGetProperty("contributes", out var contributes) || !contributes.TryGetProperty("languages", out var languages))
				return null;
			foreach (var language in languages.EnumerateArray()) {
				if (!language.TryGetProperty("id", out var id) || id.GetString() != languageId || !language.TryGetProperty("configuration", out var path))
					continue;
				using var configuration = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, path.GetString())),
					new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
				if (!configuration.RootElement.TryGetProperty("comments", out var comments))
					return null;
				string line = comments.TryGetProperty("lineComment", out var lineComment) ? lineComment.GetString() : null;
				string[] block = comments.TryGetProperty("blockComment", out var blockComment) ? blockComment.EnumerateArray().Select(sign => sign.GetString()).ToArray() : null;
				return Create(line, block);
			}
			return null;
		}

		internal static CommentSyntax FromBuiltIn(string languageId)
		{
			var comments = new RegistryOptions(ThemeName.LightPlus).GetAvailableLanguages()
				.FirstOrDefault(language => language.Id == languageId && language.Configuration?.Comments != null)?.Configuration.Comments;
			return comments == null ? null : Create(comments.LineComment, comments.BlockComment);
		}

		static CommentSyntax Create(string line, IList<string> block)
		{
			line = string.IsNullOrWhiteSpace(line) ? null : line;
			bool hasBlock = block != null && block.Count == 2 && !string.IsNullOrWhiteSpace(block[0]) && !string.IsNullOrWhiteSpace(block[1]);
			return line == null && !hasBlock ? null : new CommentSyntax(line, hasBlock ? block[0] : null, hasBlock ? block[1] : null);
		}
	}
}
