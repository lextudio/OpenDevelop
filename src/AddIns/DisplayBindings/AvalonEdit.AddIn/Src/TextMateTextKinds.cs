// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.TextMate;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>Reads from the scopes of the TextMate grammar where a file has text and not code.</summary>
	sealed class TextMateTextKinds : ITextKindService
	{
		// Their strings are the values a completion list is for.
		static readonly string[] dataLanguages = { "source.css", "source.json", "source.yaml", "source.toml", "source.ini" };

		readonly IDocument document;
		readonly TextMateHighlightingColorizer colorizer;

		public TextMateTextKinds(IDocument document, TextMateHighlightingColorizer colorizer)
		{
			this.document = document;
			this.colorizer = colorizer;
		}

		public bool IsPlainText(int offset) => IsPlainText(GetScopes(offset));

		public bool? IsStringOrComment(int offset) => IsStringOrComment(GetScopes(offset));

		public bool IsString(int offset) => IsInString(GetScopes(offset));

		IReadOnlyList<string> GetScopes(int offset)
		{
			if (offset < 0 || offset >= document.TextLength)
				return Array.Empty<string>();
			var line = document.GetLineByOffset(offset);
			return colorizer.GetScopes(line.LineNumber, offset - line.Offset);
		}

		internal static bool? IsStringOrComment(IReadOnlyList<string> scopes)
			=> scopes.Count == 0 ? null : scopes.Any(scope => Is(scope, "comment")) || IsInString(scopes);

		internal static bool IsPlainText(IReadOnlyList<string> scopes)
		{
			// The values in a documentation comment name members and parameters: <see cref="…">, <param name="…">.
			if (scopes.Any(scope => Is(scope, "comment.block.documentation")) && scopes.Any(scope => Is(scope, "string.quoted")))
				return false;
			if (scopes.Any(scope => Is(scope, "comment")))
				return true;
			if (scopes.Count == 0 || !Is(scopes[0], "source") || dataLanguages.Any(language => Is(scopes[0], language)))
				return false;
			return IsInString(scopes);
		}

		static bool IsInString(IReadOnlyList<string> scopes)
		{
			bool isText = false;
			foreach (string scope in scopes) {
				if (Is(scope, "string"))
					isText = true;
				else if (Is(scope, "meta.interpolation") || Is(scope, "meta.embedded") || Is(scope, "meta.template.expression"))
					isText = false; // the code in the braces of an interpolated string
			}
			return isText;
		}

		static bool Is(string scope, string name)
			=> scope.StartsWith(name, StringComparison.Ordinal) && (scope.Length == name.Length || scope[name.Length] == '.');
	}
}
