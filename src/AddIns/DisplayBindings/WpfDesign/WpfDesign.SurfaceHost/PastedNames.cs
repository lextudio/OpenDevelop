using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary>
	/// Gives the elements of pasted snippets names that the document does not use yet, <c>button1</c> becomes <c>button2</c> and
	/// <c>ok</c> becomes <c>ok1</c>, and lets the references between the pasted elements follow. A reference to an element that was not
	/// copied stays. The kinds of references are those of <c>XamlDesignItem.FixDesignItemReferencesOnNameChange</c>, which works on
	/// a loaded document and cannot tell the copy from the original.
	/// </summary>
	static class PastedNames
	{
		const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

		static readonly Regex elementName = new(@"(?<=[\s,{]ElementName\s*=\s*(?<quote>['""]?))[^\s,}'""]+(?=\k<quote>\s*[,}])");
		static readonly Regex reference = new(@"(?<=\{\s*(?<prefix>\w+):Reference(?:Extension)?\s+(?:Name\s*=\s*)?(?<quote>['""]?))[^\s,}'""=]+(?=\k<quote>\s*\})");

		/// <summary>The names that the elements of a XAML text declare, without those in templates.</summary>
		public static IEnumerable<string> Declared(string xaml)
			=> NameAttributes(XElement.Parse(xaml)).Select(attribute => attribute.Value);

		/// <summary>The snippets with unique names. Adds the new names to <paramref name="usedNames"/>.</summary>
		public static IReadOnlyList<string> MakeUnique(IEnumerable<string> snippets, HashSet<string> usedNames)
		{
			var roots = snippets.Select(text => XElement.Parse(text, LoadOptions.PreserveWhitespace)).ToList();
			var all = new Dictionary<string, string>(StringComparer.Ordinal);
			var own = new List<Dictionary<string, string>>();
			foreach (var root in roots)
			{
				var names = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach (var attribute in NameAttributes(root).ToList())
				{
					var old = attribute.Value;
					attribute.Value = Unique(old, usedNames);
					names.TryAdd(old, attribute.Value);
					all.TryAdd(old, attribute.Value);
				}
				own.Add(names);
			}
			// Only now all names are known: a reference can be before its element or in another snippet.
			for (var i = 0; i < roots.Count; i++)
			{
				var names = own[i];
				Follow(roots[i], name => names.TryGetValue(name, out var renamed) || all.TryGetValue(name, out renamed) ? renamed : name);
			}
			return roots.Select(root => root.ToString(SaveOptions.DisableFormatting)).ToList();
		}

		static string Unique(string name, HashSet<string> usedNames)
		{
			if (usedNames.Add(name))
				return name;
			var stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
			var suffix = 1;
			while (!usedNames.Add(stem + suffix))
				suffix++;
			return stem + suffix;
		}

		/// <summary>A template and a style have names of their own; they may be the same as those outside.</summary>
		static bool HasOwnNames(XElement element)
			=> element.Name.LocalName is "Style" || element.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !element.Name.LocalName.Contains('.');

		static bool IsReference(XElement element)
			=> element.Name.NamespaceName == Xaml && element.Name.LocalName is "Reference" or "ReferenceExtension";

		static IEnumerable<XAttribute> NameAttributes(XElement scope)
		{
			if (!IsReference(scope))
				foreach (var attribute in scope.Attributes().Where(attribute => attribute.Name.LocalName == "Name" && attribute.Name.NamespaceName is "" or Xaml))
					yield return attribute;
			foreach (var child in scope.Elements().Where(child => !HasOwnNames(child)))
				foreach (var attribute in NameAttributes(child))
					yield return attribute;
		}

		static void Follow(XElement element, Func<string, string> rename, bool inOwnScope = false)
		{
			if (HasOwnNames(element))
			{
				// A binding in a template finds the elements outside too, unless the template has the name itself.
				var hidden = element.Elements().SelectMany(NameAttributes).Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
				var outer = rename;
				rename = name => hidden.Contains(name) ? name : outer(name);
				inOwnScope = true;
			}
			if (IsReference(element) && !element.HasElements && element.Value.Trim() is { Length: > 0 } text)
				element.Value = rename(text);
			foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
			{
				if (IsReference(element) ? attribute.Name == "Name" : attribute.Name == "ElementName" && element.Name.LocalName == "Binding"
					|| !inOwnScope && NamesAnElement(element.Name.LocalName, attribute.Name.LocalName))
					attribute.Value = rename(attribute.Value);
				else if (attribute.Value.StartsWith('{') && !attribute.Value.StartsWith("{}", StringComparison.Ordinal))
				{
					var value = elementName.Replace(attribute.Value, match => rename(match.Value));
					attribute.Value = reference.Replace(value, match => element.GetNamespaceOfPrefix(match.Groups["prefix"].Value)?.NamespaceName == Xaml
						? rename(match.Value) : match.Value);
				}
			}
			foreach (var child in element.Elements())
				Follow(child, rename, inOwnScope);
		}

		static bool NamesAnElement(string element, string attribute) => attribute switch {
			"Storyboard.TargetName" or "BeginStoryboardName" => true,
			"TargetName" => element == "Setter",
			"SourceName" => element is "EventTrigger" or "Trigger" or "Condition",
			_ => false
		};
	}
}
