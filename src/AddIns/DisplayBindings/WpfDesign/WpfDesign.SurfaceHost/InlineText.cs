using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

using ICSharpCode.WpfDesign.XamlDom;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary>
	/// The text that stands beside the Runs of a TextBlock: "Hello " in <c>&lt;TextBlock&gt;Hello &lt;Run&gt;World&lt;/Run&gt;&lt;/TextBlock&gt;</c>,
	/// and the space that a line break between two Runs is. The design model has no item for it, and has dropped its spaces, so it is read from
	/// the text that the model was parsed from.
	/// </summary>
	static class InlineText
	{
		sealed class Source
		{
			public readonly Lazy<Dictionary<(int, int), XElement>?> Elements;

			public Source(string xaml) => Elements = new(() => Read(xaml));

			static Dictionary<(int, int), XElement>? Read(string xaml)
			{
				try
				{
					return XDocument.Parse(xaml, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo).Descendants()
						.ToDictionary(element => (((IXmlLineInfo)element).LineNumber, ((IXmlLineInfo)element).LinePosition));
				}
				catch (XmlException) { return null; }
			}
		}

		static readonly ConditionalWeakTable<XmlDocument, Source> sources = new();
		static readonly ConditionalWeakTable<XmlNode, object> joined = new();

		/// <summary>Tells which text the document was parsed from.</summary>
		public static void Remember(XmlDocument document, string xaml) => sources.AddOrUpdate(document, new Source(xaml));

		/// <summary>Has a new inline written directly after what precedes it: a line break there would be a space.</summary>
		public static void Join(XmlNode inline) => joined.AddOrUpdate(inline, inline);

		public static bool IsJoined(XmlNode node) => joined.TryGetValue(node, out _);

		/// <summary>The text before each of the child elements and after the last one, null when it cannot be told for sure.</summary>
		public static string[]? Around(XmlElement textBlock)
		{
			var inlines = textBlock.ChildNodes.OfType<XmlElement>().Where(child => !child.LocalName.Contains('.')).ToList();
			if (textBlock.ChildNodes.OfType<XmlElement>().Any(child => child.LocalName == "TextBlock.Inlines"))
				return null;
			if (inlines.All(IsJoined))
				return textBlock.ChildNodes.OfType<XmlCharacterData>().Any(node => node is XmlText or XmlCDataSection && !string.IsNullOrWhiteSpace(node.Value))
					? null : Enumerable.Repeat("", inlines.Count + 1).ToArray();
			if (!sources.TryGetValue(textBlock.OwnerDocument, out var source) || source.Elements.Value is not { } elements
				|| KeyOf(textBlock) is not { } key || !elements.TryGetValue(key, out var written)
				|| written.AncestorsAndSelf().Any(element => element.Attribute(XNamespace.Xml + "space")?.Value == "preserve"))
				return null;
			var texts = new List<StringBuilder> { new() };
			foreach (var node in written.Nodes())
			{
				if (node is XText text)
					texts[^1].Append(text.Value);
				else if (node is XElement element && !element.Name.LocalName.Contains('.'))
				{
					if (texts.Count > inlines.Count || KeyOf(inlines[texts.Count - 1]) != (((IXmlLineInfo)element).LineNumber, ((IXmlLineInfo)element).LinePosition))
						return null;
					texts.Add(new());
				}
			}
			if (texts.Count != inlines.Count + 1 || texts.Any(text => BreaksEastAsianText(text.ToString())))
				return null;
			var result = texts.Select(text => Collapse(text.ToString())).ToArray();
			result[0] = result[0].TrimStart(' ');
			result[^1] = result[^1].TrimEnd(' ');
			return result;
		}

		static (int, int)? KeyOf(XmlElement element)
			=> element is PositionXmlElement positioned && positioned.HasLineInfo() ? (positioned.LineNumber, positioned.LinePosition) : null;

		// Not char.IsWhiteSpace: XAML keeps a no-break space.
		static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

		static string Collapse(string text)
		{
			var result = new StringBuilder();
			foreach (var c in text)
				if (!IsSpace(c))
					result.Append(c);
				else if (result.Length == 0 || result[^1] != ' ')
					result.Append(' ');
			return result.ToString();
		}

		/// <summary>XAML drops a line break between two East Asian characters, by rules that are not repeated here.</summary>
		static bool BreaksEastAsianText(string text)
		{
			for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1))
				if (text[..at].TrimEnd() is { Length: > 0 } before && text[at..].TrimStart() is { Length: > 0 } after && before[^1] >= 0x1100 && after[0] >= 0x1100)
					return true;
			return false;
		}
	}
}
