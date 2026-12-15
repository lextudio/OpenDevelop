#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	/// <summary>The parts of a symbol's XML documentation that parameter help shows, as Markdown.</summary>
	sealed class DocumentationText
	{
		readonly XElement root;

		DocumentationText(XElement root) => this.root = root;

		/// <summary>Null when the symbol has no documentation, or none that can be read.</summary>
		public static DocumentationText? Read(ISymbol symbol, CancellationToken cancellationToken)
		{
			var xml = (symbol is IMethodSymbol { ReducedFrom: { } reduced } ? reduced : symbol.OriginalDefinition).GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
			if (string.IsNullOrWhiteSpace(xml))
				return null;
			try {
				// A reference assembly's documentation comes without an element around it.
				return new DocumentationText(XElement.Parse("<doc>" + xml + "</doc>", LoadOptions.PreserveWhitespace));
			} catch (XmlException) {
				return null;
			}
		}

		public string? Summary => Text(root.Descendants("summary").FirstOrDefault());

		public string? Parameter(string name) => Text(root.Descendants("param").FirstOrDefault(element => (string?)element.Attribute("name") == name));

		static string? Text(XElement? element)
		{
			if (element is null)
				return null;
			var text = Regex.Replace(string.Concat(element.Nodes().Select(Text)), @"\s+", " ").Trim();
			return text.Length == 0 ? null : text;
		}

		static string Text(XNode node) => node switch {
			XText text => Escape(text.Value),
			XElement { Name.LocalName: "see" or "seealso" or "paramref" or "typeparamref" } reference when reference.IsEmpty
				=> "`" + ShortName((string?)reference.Attribute("cref") ?? (string?)reference.Attribute("langword") ?? (string?)reference.Attribute("name") ?? (string?)reference.Attribute("href") ?? string.Empty) + "`",
			XElement { Name.LocalName: "c" or "code" } code => "`" + code.Value.Trim() + "`",
			XElement { Name.LocalName: "para" } paragraph => " " + string.Concat(paragraph.Nodes().Select(Text)) + " ",
			XElement other => string.Concat(other.Nodes().Select(Text)),
			_ => string.Empty,
		};

		// "M:System.String.Format(System.String,System.Object)" is Format.
		static string ShortName(string reference)
		{
			if (reference.Length < 2 || reference[1] != ':')
				return reference;
			int end = reference.IndexOf('(');
			var name = end < 0 ? reference : reference.Substring(0, end);
			return Regex.Replace(name.Substring(Math.Max(1, name.LastIndexOf('.')) + 1), @"`+\d+", string.Empty);
		}

		static string Escape(string text) => Regex.Replace(text, @"[\\`*_\[\]<>]", @"\$0");
	}

	static class SymbolExtensions
	{
		public static System.Collections.Immutable.ImmutableArray<IParameterSymbol> GetParameters(this ISymbol symbol) => symbol switch {
			IMethodSymbol method => method.Parameters,
			IPropertySymbol property => property.Parameters,
			_ => System.Collections.Immutable.ImmutableArray<IParameterSymbol>.Empty,
		};
	}
}
