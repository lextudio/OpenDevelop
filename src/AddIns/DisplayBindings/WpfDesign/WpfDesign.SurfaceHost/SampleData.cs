using System;
using System.Linq;
using System.Windows.Controls;
using System.Xml;

using ICSharpCode.WpfDesign.Designer.Xaml;
using ICSharpCode.WpfDesign.XamlDom;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary><c>d:ItemsSource="{d:SampleData}"</c> on a list, which the Properties pad and the light bulb show as a check box.</summary>
	static class SampleData
	{
		/// <summary>The name of the row, which is no property of the control.</summary>
		public const string PropertyName = "ShowSampleData";

		const string DesignNamespace = "http://schemas.microsoft.com/expression/blend/2008";
		const string CompatibilityNamespace = "http://schemas.openxmlformats.org/markup-compatibility/2006";
		const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

		/// <summary>Whether the list shows sample data; null when it cannot: no list, items of its own, or another design-time source.</summary>
		public static bool? IsShown(DesignItem item)
		{
			if (item is not XamlDesignItem xamlItem || item.Component is not (ListBox or DataGrid or ComboBox) && item.Component?.GetType() != typeof(ItemsControl)
				|| item.Properties["Items"].CollectionElements.Count > 0)
				return null;
			var element = xamlItem.XamlObject.XmlElement;
			if (element.ChildNodes.OfType<XmlElement>().Any(child => child.NamespaceURI == DesignNamespace && child.LocalName.EndsWith(".ItemsSource", StringComparison.Ordinal)))
				return null;
			var attribute = element.GetAttributeNode("ItemsSource", DesignNamespace);
			if (attribute == null)
				return false;
			var separator = attribute.Value.IndexOf(":SampleData", StringComparison.Ordinal);
			return separator > 1 && attribute.Value[0] == '{' && element.GetNamespaceOfPrefix(attribute.Value[1..separator].Trim()) == DesignNamespace ? true : null;
		}

		public static void Write(XmlElement element, bool show)
		{
			if (!show)
			{
				element.RemoveAttribute("ItemsSource", DesignNamespace);
				return;
			}
			var prefix = DesignPrefix(element);
			var attribute = element.OwnerDocument.CreateAttribute(prefix, "ItemsSource", DesignNamespace);
			attribute.Value = "{" + prefix + ":SampleData}";
			element.SetAttributeNode(attribute);
		}

		// The build must ignore the namespace, or it fails on the attribute.
		static string DesignPrefix(XmlElement element)
		{
			var root = element.OwnerDocument.DocumentElement!;
			var prefix = element.GetPrefixOfNamespace(DesignNamespace);
			if (prefix.Length == 0)
				prefix = Declare(root, "d", DesignNamespace);
			else if (!root.HasAttribute(prefix, XmlnsNamespace))
				return prefix; // declared elsewhere, such as by the project's implicit namespaces
			var ignorable = root.GetAttribute("Ignorable", CompatibilityNamespace);
			if (ignorable.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(prefix))
				return prefix;
			var compatibility = root.GetPrefixOfNamespace(CompatibilityNamespace);
			if (compatibility.Length == 0)
				compatibility = Declare(root, "mc", CompatibilityNamespace);
			var attribute = root.OwnerDocument.CreateAttribute(compatibility, "Ignorable", CompatibilityNamespace);
			attribute.Value = (ignorable + " " + prefix).Trim();
			root.SetAttributeNode(attribute);
			return prefix;
		}

		static string Declare(XmlElement root, string name, string xmlNamespace)
		{
			var prefix = name;
			for (var number = 1; root.GetNamespaceOfPrefix(prefix).Length > 0; number++)
				prefix = name + number;
			root.SetAttribute("xmlns:" + prefix, xmlNamespace);
			return prefix;
		}
	}
}
