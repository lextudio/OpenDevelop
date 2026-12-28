using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>An element with a name in a XAML file, for which WPF's markup compiler writes a field.</summary>
	/// <param name="Namespace">The XML namespace of the element.</param>
	/// <param name="Modifier">x:FieldModifier, or empty.</param>
	public readonly record struct XamlCodeName(string Name, string Namespace, string Element, string Modifier);

	/// <summary>What a WPF XAML file adds to its class: the code sees it, so the language service needs it before a build writes it.</summary>
	public sealed class XamlCodeNames
	{
		const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

		XamlCodeNames(string className, XElement root, IReadOnlyList<XamlCodeName> names)
		{
			ClassName = className;
			RootNamespace = root.Name.NamespaceName;
			RootElement = root.Name.LocalName;
			IsGenericRoot = root.Attribute(XName.Get("TypeArguments", XamlNamespace)) != null;
			Names = names;
		}

		/// <summary>x:Class, with its namespace.</summary>
		public string ClassName { get; }
		public string RootNamespace { get; }
		public string RootElement { get; }
		public bool IsGenericRoot { get; }
		public IReadOnlyList<XamlCodeName> Names { get; }

		/// <summary>Two texts with the same signature give the same code.</summary>
		public string Signature => string.Join("|", Names.Select(name => name.ToString()).OrderBy(name => name, StringComparer.Ordinal)
			.Prepend(ClassName + " " + RootNamespace + " " + RootElement + " " + IsGenericRoot));

		/// <summary>Null while the text is no XML, as during typing; a file without x:Class has an empty <see cref="ClassName"/>.</summary>
		public static XamlCodeNames? Parse(string text)
		{
			XElement? root;
			try {
				using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
				root = XDocument.Load(reader).Root;
			} catch (XmlException) {
				return null;
			}
			if (root == null)
				return null;
			var names = new List<XamlCodeName>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			Collect(root);
			return new XamlCodeNames(root.Attribute(XName.Get("Class", XamlNamespace))?.Value.Trim() ?? "", root, names);

			void Collect(XElement element)
			{
				bool isProperty = element.Name.LocalName.Contains('.');
				if (!isProperty) {
					var name = (element.Attribute(XName.Get("Name", XamlNamespace)) ?? element.Attribute("Name"))?.Value.Trim();
					if (IsIdentifier(name) && seen.Add(name!))
						names.Add(new XamlCodeName(name!, element.Name.NamespaceName, element.Name.LocalName,
							element.Attribute(XName.Get("FieldModifier", XamlNamespace))?.Value.Trim().ToLowerInvariant() ?? ""));
					// The names in a template are its own: a page can use it many times.
					if (element.Name.LocalName.EndsWith("Template", StringComparison.Ordinal))
						return;
				}
				foreach (var child in element.Elements())
					Collect(child);
			}
		}

		static bool IsIdentifier(string? name) => !string.IsNullOrEmpty(name) && !char.IsDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');
	}
}
