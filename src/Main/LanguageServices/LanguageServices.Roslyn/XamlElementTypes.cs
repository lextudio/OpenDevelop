using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	/// <summary>Finds the .NET type of a XAML element, from the XmlnsDefinition attributes of the referenced assemblies.</summary>
	sealed class XamlElementTypes
	{
		/// <summary>The public types of the namespaces that an assembly gives to XAML, by XML namespace and name.</summary>
		static readonly ConcurrentDictionary<(string Path, long Written), IReadOnlyDictionary<(string, string), string>> assemblies = new();

		readonly IReadOnlyList<string> references;

		public XamlElementTypes(IReadOnlyList<string> references) => this.references = references;

		public string? TypeOf(string xmlNamespace, string element)
		{
			if (xmlNamespace.StartsWith("clr-namespace:", StringComparison.Ordinal)) {
				var space = xmlNamespace.Substring("clr-namespace:".Length).Split(';')[0].Trim();
				return space.Length == 0 ? element : space + "." + element;
			}
			foreach (var path in references) {
				try {
					if (assemblies.GetOrAdd((path, File.GetLastWriteTimeUtc(path).Ticks), key => Read(key.Path)).TryGetValue((xmlNamespace, element), out var type))
						return type;
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException) {
				}
			}
			return null;
		}

		static IReadOnlyDictionary<(string, string), string> Read(string path)
		{
			var types = new Dictionary<(string, string), string>();
			if (!File.Exists(path))
				return types;
			using var file = new PEReader(File.OpenRead(path));
			if (!file.HasMetadata)
				return types;
			var metadata = file.GetMetadataReader();
			if (!metadata.IsAssembly)
				return types;
			var spaces = new List<(string Xml, string Clr)>();
			foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes()) {
				var attribute = metadata.GetCustomAttribute(handle);
				if (attribute.Constructor.Kind != HandleKind.MemberReference
					|| metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is not { Kind: HandleKind.TypeReference } parent
					|| metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name) != "XmlnsDefinitionAttribute")
					continue;
				var value = metadata.GetBlobReader(attribute.Value);
				if (value.ReadUInt16() == 1 && value.ReadSerializedString() is { } xml && value.ReadSerializedString() is { } clr)
					spaces.Add((xml, clr));
			}
			if (spaces.Count == 0)
				return types;
			var byClr = spaces.ToLookup(space => space.Clr, space => space.Xml);
			// A reference assembly forwards no type of these; one that does names it with its real namespace all the same.
			foreach (var handle in metadata.TypeDefinitions) {
				var type = metadata.GetTypeDefinition(handle);
				if ((type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public)
					Add(metadata.GetString(type.Namespace), metadata.GetString(type.Name));
			}
			foreach (var handle in metadata.ExportedTypes) {
				var type = metadata.GetExportedType(handle);
				if (type.IsForwarder)
					Add(metadata.GetString(type.Namespace), metadata.GetString(type.Name));
			}
			return types;

			void Add(string space, string name)
			{
				foreach (var xml in byClr[space])
					types.TryAdd((xml, name), space + "." + name);
			}
		}
	}
}
