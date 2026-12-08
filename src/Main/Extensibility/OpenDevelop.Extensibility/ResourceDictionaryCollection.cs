using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace OpenDevelop.Extensibility.ToolWindows
{
	/// <summary>
	/// The resource dictionaries of a <see cref="RemoteUserControl"/> (VS's ResourceDictionaryCollection): each a XAML
	/// document whose root is a <c>ResourceDictionary</c>. The IDE never loads code from the extension, so a dictionary
	/// may use only the IDE's UI framework types, as the control's XAML does.
	/// </summary>
	public sealed class ResourceDictionaryCollection : IEnumerable<string>
	{
		const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

		readonly Assembly owner;
		readonly List<string> dictionaries = new();

		internal ResourceDictionaryCollection(Assembly owner)
		{
			this.owner = owner;
		}

		public int Count => dictionaries.Count;

		/// <summary>Adds a dictionary given as XAML text.</summary>
		public void AddXamlString(string xaml)
		{
			if (xaml == null)
				throw new ArgumentNullException(nameof(xaml));
			XElement root;
			try {
				root = XElement.Parse(xaml);
			} catch (System.Xml.XmlException ex) {
				throw new ArgumentException("The resource dictionary is not well-formed XAML: " + ex.Message, nameof(xaml), ex);
			}
			if (root.Name != XName.Get("ResourceDictionary", Presentation))
				throw new ArgumentException("The root of a resource dictionary must be a ResourceDictionary, not " + root.Name.LocalName + ".", nameof(xaml));
			dictionaries.Add(xaml);
		}

		/// <summary>
		/// Adds a dictionary embedded in the extension's assembly (the control's own, or the caller's) under
		/// <paramref name="resourceName"/>, as its manifest resource name or relative to the assembly's name.
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public void AddEmbeddedResource(string resourceName)
		{
			if (string.IsNullOrEmpty(resourceName))
				throw new ArgumentException("A resource name is needed.", nameof(resourceName));
			Assembly caller = Assembly.GetCallingAssembly();
			foreach (Assembly assembly in new[] { owner, caller }.Distinct()) {
				foreach (string name in new[] { resourceName, assembly.GetName().Name + "." + resourceName }) {
					using Stream? stream = assembly.GetManifestResourceStream(name);
					if (stream != null) {
						using var reader = new StreamReader(stream);
						AddXamlString(reader.ReadToEnd());
						return;
					}
				}
			}
			throw new FileNotFoundException($"No embedded resource {resourceName} in {owner.GetName().Name}" + (caller != owner ? " or " + caller.GetName().Name : "") + ".", resourceName);
		}

		public IEnumerator<string> GetEnumerator() => dictionaries.GetEnumerator();

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		/// <summary>
		/// <paramref name="xaml"/> with <paramref name="dictionaries"/> merged into its root's resources: an existing
		/// ResourceDictionary gets them as merged dictionaries; loose resources are moved into a new one first.
		/// </summary>
		internal static string Merge(string xaml, IEnumerable<string> dictionaries)
		{
			XDocument document = XDocument.Parse(xaml, LoadOptions.PreserveWhitespace);
			XElement root = document.Root!;
			XName resourcesName = root.Name.Namespace + (root.Name.LocalName + ".Resources");
			XName dictionaryName = XName.Get("ResourceDictionary", Presentation);
			XName mergedName = XName.Get("ResourceDictionary.MergedDictionaries", Presentation);

			XElement? resources = root.Element(resourcesName);
			if (resources == null) {
				resources = new XElement(resourcesName);
				root.AddFirst(resources);
			}
			List<XElement> content = resources.Elements().ToList();
			XElement dictionary;
			if (content.Count == 1 && content[0].Name == dictionaryName) {
				dictionary = content[0];
			} else {
				// Loose resources (an implicit dictionary): move them into an explicit one that can merge others.
				dictionary = new XElement(dictionaryName, content);
				foreach (XElement item in content)
					item.Remove();
				resources.Add(dictionary);
			}
			XElement? merged = dictionary.Element(mergedName);
			if (merged == null) {
				merged = new XElement(mergedName);
				dictionary.AddFirst(merged);
			}
			foreach (string added in dictionaries)
				merged.Add(XElement.Parse(added));
			return document.ToString(SaveOptions.DisableFormatting);
		}
	}
}
