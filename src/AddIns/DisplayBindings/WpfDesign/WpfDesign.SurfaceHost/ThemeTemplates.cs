using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary>
	/// The templates of WPF's own controls as their theme writes them. The runtime has them only in compiled form, and what XamlWriter
	/// makes of that has lost every name, so its triggers point at nothing; the source of the theme (dotnet/wpf, MIT) is embedded
	/// instead, as Blend ships it too.
	/// </summary>
	static class ThemeTemplates
	{
		static readonly XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
		static readonly XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
		static readonly Regex resourceReference = new(@"\{(?<kind>StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?(?<key>[^{}\s,=]+)\s*\}", RegexOptions.CultureInvariant);

		static readonly Lazy<XElement> theme = new(() => {
			using var stream = typeof(ThemeTemplates).Assembly.GetManifestResourceStream("SystemThemes.Aero2.NormalColor.xml")
				?? throw new InvalidOperationException("The source of the theme is missing.");
			return XElement.Load(stream);
		});

		/// <summary>The template that the theme gives a control in its present state, after the resources of the theme it needs, each with
		/// the key it is to have; <paramref name="newKey"/> makes a free one from a name. Null when the theme has none for it.</summary>
		public static IReadOnlyList<(string Key, XElement Element)>? Find(Control control, string templateKey, Func<string, string> newKey)
		{
			var styleKey = (typeof(FrameworkElement).GetField("DefaultStyleKeyProperty", BindingFlags.Static | BindingFlags.NonPublic)
				?.GetValue(null) as DependencyProperty) is { } property ? control.GetValue(property) as Type : null;
			if (styleKey == null || styleKey.Assembly != typeof(Control).Assembly)
				return null;
			var style = theme.Value.Elements(presentation + "Style").FirstOrDefault(candidate => (Key(candidate) ?? TypeName((string?)candidate.Attribute("TargetType"))) is { } key
				&& (key == styleKey.Name || TypeName(key) == styleKey.Name));
			XElement? template = null;
			while (style != null && (template = TemplateOf(style, control)) == null)
				style = Referenced((string?)style.Attribute("BasedOn"));
			if (template == null)
				return null;

			var result = new List<(string, XElement)>();
			var names = new Dictionary<string, string>(StringComparer.Ordinal);
			result.Add((templateKey, Copy(template, control.GetType().Name, names, result, newKey)));
			return result;
		}

		static XElement? TemplateOf(XElement style, Control control)
		{
			var setters = style.Elements(presentation + "Setter");
			foreach (var trigger in style.Elements(presentation + "Style.Triggers").Elements(presentation + "Trigger"))
				if (Applies(trigger, control))
					setters = setters.Concat(trigger.Elements(presentation + "Setter"));
			var setter = setters.LastOrDefault(candidate => (string?)candidate.Attribute("Property") == "Template");
			return setter?.Element(presentation + "Setter.Value")?.Element(presentation + "ControlTemplate") ?? Referenced((string?)setter?.Attribute("Value"));
		}

		static bool Applies(XElement trigger, Control control)
		{
			var property = System.ComponentModel.DependencyPropertyDescriptor.FromName((string?)trigger.Attribute("Property") ?? "", control.GetType(), control.GetType());
			return property != null && string.Equals(Convert.ToString(property.GetValue(control), System.Globalization.CultureInfo.InvariantCulture),
				(string?)trigger.Attribute("Value"), StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>A copy in which the theme's own resources, whose keys in the source are single odd characters, have readable new keys;
		/// those resources are added to the result before the element that uses them.</summary>
		static XElement Copy(XElement source, string owner, Dictionary<string, string> names, List<(string, XElement)> result, Func<string, string> newKey)
		{
			var copy = new XElement(source);
			foreach (var key in copy.Descendants().Attributes(xaml + "Key").Where(key => key.Value.Any(character => character > 127))) {
				if (!names.TryGetValue(key.Value, out var name))
					names.Add(key.Value, name = newKey(owner + Kind(key.Parent!)));
				key.Value = name;
			}
			foreach (var attribute in copy.DescendantsAndSelf().Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).ToList()) {
				if (attribute.Parent!.Name.LocalName is "StaticResource" or "DynamicResource" && attribute.Name == "ResourceKey")
					attribute.Value = Renamed(attribute.Value);
				else
					attribute.Value = resourceReference.Replace(attribute.Value, match => "{" + match.Groups["kind"].Value + " " + Renamed(match.Groups["key"].Value) + "}");
			}
			// Prefixes inside values ({x:Type theme:...}) must be declared too, and the theme's own types need their assembly.
			foreach (var declaration in source.AncestorsAndSelf().Attributes().Where(attribute => attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.Xmlns)) {
				var name = declaration.Name.LocalName;
				var own = declaration.Value.StartsWith("clr-namespace:", StringComparison.Ordinal) && !declaration.Value.Contains(";assembly=");
				XNamespace target = own ? declaration.Value + ";assembly=PresentationFramework.Aero2" : declaration.Value;
				var used = false;
				foreach (var element in copy.DescendantsAndSelf()) {
					if (element.Name.Namespace == declaration.Value) {
						element.Name = target + element.Name.LocalName;
						used = true;
					}
					used |= element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration
						&& (attribute.Name.Namespace == declaration.Value || attribute.Value.Contains(name + ":", StringComparison.Ordinal)));
				}
				copy.Attributes(XNamespace.Xmlns + name).Remove();
				if (used)
					copy.Add(new XAttribute(XNamespace.Xmlns + name, target.NamespaceName));
			}
			return copy;

			string Renamed(string key)
			{
				if (names.TryGetValue(key, out var known))
					return known;
				if (Entry(key) is not { } entry)
					return key;
				var name = newKey(owner + Kind(entry));
				names.Add(key, name);
				result.Add((name, Copy(entry, owner, names, result, newKey)));
				return name;
			}
		}

		static string Kind(XElement resource) => resource.Name.LocalName.EndsWith("Brush", StringComparison.Ordinal) ? "Brush" : resource.Name.LocalName;

		static XElement? Referenced(string? value)
		{
			if (value == null)
				return null;
			if (resourceReference.Match(value) is { Success: true } match)
				return Entry(match.Groups["key"].Value);
			return Regex.Match(value, @"^\{(?:StaticResource|DynamicResource)\s+(\{.*\})\}$") is { Success: true } nested ? Entry(nested.Groups[1].Value) : null;
		}

		static XElement? Entry(string key) => theme.Value.Elements().FirstOrDefault(element => Key(element) == key);

		static string? Key(XElement element) => (string?)element.Attribute(xaml + "Key");

		static string? TypeName(string? value) => value != null && Regex.Match(value, @"^\{x:Type (\w+)\}$") is { Success: true } match ? match.Groups[1].Value : value;
	}
}
