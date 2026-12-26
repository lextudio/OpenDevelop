#nullable enable
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>Finds in the text of a page the resource that a property refers to, and the place where the page defines it. The elements
	/// come from a document of exactly this text, parsed with <see cref="LoadOptions.SetLineInfo"/>.</summary>
	public static class ResourceReferenceSource
	{
		static readonly XName KeyName = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");

		static readonly Regex Reference = new(@"\{\s*(?:StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?(?<key>[^{}\s,=]+)\s*\}", RegexOptions.CultureInvariant);

		/// <summary>The key, and where it stands in the text, when the whole value of the property is a reference: an attribute
		/// (<c>Background="{StaticResource Accent}"</c>) or an element
		/// (<c>&lt;Button.Background>&lt;StaticResource ResourceKey="Accent"/>&lt;/Button.Background></c>). Null for any other value.</summary>
		public static (string Key, int Offset)? Find(string text, XElement element, string propertyName)
		{
			var attribute = element.Attributes().FirstOrDefault(candidate => candidate.Name.LocalName == propertyName);
			if (attribute != null) {
				// The whole value: a converter inside a binding is not the value of the property.
				if (Reference.Match(attribute.Value).Value is not { Length: > 0 } reference || reference != attribute.Value.Trim() || OffsetOf(text, attribute) is not { } start)
					return null;
				var inSource = Reference.Match(text, start);
				return inSource.Success ? (inSource.Groups["key"].Value, inSource.Groups["key"].Index) : null;
			}
			// The property may be named after a base class: <Control.Background> in a Button.
			var property = element.Elements().FirstOrDefault(candidate => candidate.Name.LocalName is var name && name.Contains('.')
				&& (name == propertyName || name.EndsWith("." + propertyName, StringComparison.Ordinal)));
			if (property == null || property.Elements().Count() != 1 || property.Nodes().OfType<XText>().Any(node => !string.IsNullOrWhiteSpace(node.Value)))
				return null;
			var value = property.Elements().Single();
			if (value.Name.LocalName is not ("StaticResource" or "DynamicResource" or "StaticResourceExtension" or "DynamicResourceExtension")
				|| value.Attribute("ResourceKey") is not { } key || key.Value.Trim() is not { Length: > 0 } keyText || keyText.StartsWith('{')
				|| OffsetOf(text, key) is not { } name)
				return null;
			var quote = text.IndexOfAny(new[] { '"', '\'' }, name);
			var offset = quote < 0 ? -1 : text.IndexOf(keyText, quote + 1, StringComparison.Ordinal);
			return offset < 0 ? null : (keyText, offset);
		}

		/// <summary>The place of the key in the resources that the element sees in its own page: its own, then those of each element around it.</summary>
		public static (int Line, int Column)? FindDefinition(XElement element, string key)
		{
			foreach (var owner in element.AncestorsAndSelf()) {
				var resources = owner.Elements().Where(candidate => candidate.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal))
					.SelectMany(candidate => candidate.Elements())
					.SelectMany(candidate => candidate.Name.LocalName == "ResourceDictionary" && candidate.Attribute(KeyName) == null ? candidate.Elements() : new[] { candidate });
				if (resources.Select(candidate => candidate.Attribute(KeyName)).FirstOrDefault(candidate => candidate?.Value == key) is IXmlLineInfo info && info.HasLineInfo())
					return (info.LineNumber, info.LinePosition);
			}
			return null;
		}

		static int? OffsetOf(string text, IXmlLineInfo info)
			=> info.HasLineInfo() ? new ICSharpCode.AvalonEdit.Document.TextDocument(text).GetOffset(info.LineNumber, info.LinePosition) : null;
	}
}
