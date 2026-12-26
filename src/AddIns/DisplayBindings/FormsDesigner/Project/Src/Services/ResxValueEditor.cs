// Copyright (c) 2026 OpenDevelop contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>An entry of a .resx file. The type names its assembly in full or by an alias that every form's .resx uses.</summary>
	internal sealed record ResxEntry(string Type, string MimeType, string Value);

	/// <summary>The values that a localizable form keeps in its .resx: texts, and what a type converter reads from a text. As with
	/// images, only the entry concerned is written and the rest of the document keeps every byte. The designer host uses this too.</summary>
	internal static partial class ResxImageResourceEditor
	{
		const string LocalizableKey = "$this.Localizable";

		/// <summary>The assemblies that Visual Studio names by an alias in the .resx of a form.</summary>
		static readonly (string Alias, string Name)[] aliases = {
			("mscorlib", "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"),
			("System.Drawing", "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"),
			("System.Windows.Forms", "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")
		};

		/// <summary>Stores <paramref name="value"/> under <paramref name="resourceKey"/>. <paramref name="type"/> is "Type, Assembly", or
		/// empty for a text.</summary>
		public static byte[] SetValue(byte[] resourceBytes, string resourceKey, string type, string value)
		{
			var (text, encoding, preamble) = Decode(resourceBytes);
			var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
			var content = EscapeText(value).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newline, StringComparison.Ordinal);
			var entry = "<data name=\"" + EscapeAttribute(resourceKey) + "\""
				+ (type.Length == 0 ? " xml:space=\"preserve\"" : " type=\"" + EscapeAttribute(type) + "\"") + ">" + newline
				+ "    <value>" + content + "</value>" + newline + "  </data>";
			if (TryFindElement(text, "data", resourceKey, out var data)) {
				if (AttributeValue(data.Attributes, "mimetype").Length > 0)
					throw new NotSupportedException("The resource '" + resourceKey + "' is a binary object, so it will not be replaced.");
				// An entry of another type (Visual Studio's null reference), or one without a value, is written anew.
				if (TypeName(AttributeValue(data.Attributes, "type")) == TypeName(type)
					&& TryFindValue(text, data.BodyStart, data.EndStart, out var valueStart, out var valueEnd))
					return Encode(text.Substring(0, valueStart) + content + text.Substring(valueEnd), encoding, preamble);
				return Encode(text.Substring(0, data.Start) + entry + text.Substring(data.End), encoding, preamble);
			}
			return Encode(Append(text, AliasFor(text, type, newline) + entry, newline), encoding, preamble);
		}

		/// <summary>Removes the entry <paramref name="resourceKey"/>. The document is unchanged when there is none.</summary>
		public static byte[] RemoveValue(byte[] resourceBytes, string resourceKey)
		{
			var (text, encoding, preamble) = Decode(resourceBytes);
			return TryFindElement(text, "data", resourceKey, out var data)
				? Encode(RemoveElement(text, data), encoding, preamble) : resourceBytes;
		}

		/// <summary>Removes everything that belongs to the object that the form's code calls <paramref name="name"/>. The same bytes when there is nothing.</summary>
		public static byte[] RemoveValuesOf(byte[] resourceBytes, string name)
		{
			var (text, encoding, preamble) = Decode(resourceBytes);
			var entries = new List<(string Element, string Key)>();
			for (var offset = 0; TryReadTag(text, ref offset, out var tag);)
				if (!tag.IsClosing && tag.Name is "data" or "metadata" && AttributeValue(tag.Attributes, "name") is { } key
					&& key.TrimStart('>').StartsWith(name + ".", StringComparison.Ordinal))
					entries.Add((tag.Name, key));
			foreach (var (element, key) in entries)
				if (TryFindElement(text, element, key, out var entry)) text = RemoveElement(text, entry);
			return entries.Count == 0 ? resourceBytes : Encode(text, encoding, preamble);
		}

		/// <summary>Whether any entry belongs to the object that the form's code calls <paramref name="name"/>.</summary>
		public static bool HasValuesOf(byte[] resourceBytes, string name)
		{
			var text = Decode(resourceBytes).Text;
			for (var offset = 0; TryReadTag(text, ref offset, out var tag);)
				if (!tag.IsClosing && tag.Name == "data" && AttributeValue(tag.Attributes, "name").TrimStart('>').StartsWith(name + ".", StringComparison.Ordinal))
					return true;
			return false;
		}

		/// <summary>The keys of all entries.</summary>
		public static IReadOnlyList<string> Names(byte[] resourceBytes)
		{
			var text = Decode(resourceBytes).Text;
			var result = new List<string>();
			for (var offset = 0; TryReadTag(text, ref offset, out var tag);)
				if (!tag.IsClosing && tag.Name == "data") result.Add(AttributeValue(tag.Attributes, "name"));
			return result;
		}

		/// <summary>The entry of that key, or null. An alias of an assembly that other files need not have gives way to the assembly's name.</summary>
		public static ResxEntry EntryOf(byte[] resourceBytes, string resourceKey)
		{
			var text = Decode(resourceBytes).Text;
			if (!TryFindElement(text, "data", resourceKey, out var data) || !TryFindValue(text, data.BodyStart, data.EndStart, out var start, out var end)) return null;
			var type = AttributeValue(data.Attributes, "type");
			var comma = type.IndexOf(',');
			var assembly = comma < 0 ? "" : type.Substring(comma + 1).Trim();
			if (assembly.Length > 0 && !Array.Exists(aliases, item => item.Alias == assembly))
				for (var offset = 0; TryReadTag(text, ref offset, out var tag);)
					if (!tag.IsClosing && tag.Name == "assembly" && AttributeValue(tag.Attributes, "alias") == assembly)
						type = type.Substring(0, comma + 1) + " " + AttributeValue(tag.Attributes, "name");
			return new ResxEntry(type, AttributeValue(data.Attributes, "mimetype"), System.Net.WebUtility.HtmlDecode(text.Substring(start, end - start)));
		}

		/// <summary>Stores the entry under that key, in place of the one there is.</summary>
		public static byte[] SetEntry(byte[] resourceBytes, string resourceKey, ResxEntry entry)
		{
			var (text, encoding, preamble) = Decode(RemoveValue(resourceBytes, resourceKey));
			var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
			var element = "<data name=\"" + EscapeAttribute(resourceKey) + "\"" + (entry.Type.Length == 0 ? "" : " type=\"" + EscapeAttribute(entry.Type) + "\"")
				+ " mimetype=\"" + EscapeAttribute(entry.MimeType) + "\">" + newline
				+ "    <value>" + EscapeText(entry.Value).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newline, StringComparison.Ordinal) + "</value>" + newline + "  </data>";
			return Encode(Append(text, AliasFor(text, entry.Type, newline) + element, newline), encoding, preamble);
		}

		/// <summary>The line that a type needs before it when it names its assembly by an alias that the file does not have yet.</summary>
		static string AliasFor(string text, string type, string newline)
		{
			var assembly = type.Contains(',') ? type.Substring(type.IndexOf(',') + 1).Trim() : "";
			foreach (var (alias, name) in aliases)
				if (alias == assembly && !HasAlias(text, alias))
					return "<assembly alias=\"" + alias + "\" name=\"" + name + "\" />" + newline + "  ";
			return "";
		}

		/// <summary>Whether the .resx says that its form is localizable, as Visual Studio records it.</summary>
		public static bool IsLocalizable(byte[] resourceBytes)
		{
			var text = Decode(resourceBytes).Text;
			return TryFindElement(text, "metadata", LocalizableKey, out var data)
				&& TryFindValue(text, data.BodyStart, data.EndStart, out var start, out var end)
				&& text.Substring(start, end - start).Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
		}

		public static byte[] SetLocalizable(byte[] resourceBytes)
		{
			if (IsLocalizable(resourceBytes)) return resourceBytes;
			var (text, encoding, preamble) = Decode(resourceBytes);
			if (TryFindElement(text, "metadata", LocalizableKey, out var old)) text = RemoveElement(text, old);
			var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
			return Encode(Append(text, "<metadata name=\"" + LocalizableKey + "\" type=\"System.Boolean, " + aliases[0].Name + "\">" + newline
				+ "    <value>True</value>" + newline + "  </metadata>", newline), encoding, preamble);
		}

		static string Append(string text, string entry, string newline)
		{
			var rootEnd = FindRootEnd(text);
			return text.Insert(rootEnd, (rootEnd > 0 && text[rootEnd - 1] != '\n' ? newline : "") + "  " + entry + newline);
		}

		static bool HasAlias(string text, string alias)
		{
			for (var offset = 0; TryReadTag(text, ref offset, out var tag);)
				if (!tag.IsClosing && tag.Name == "assembly" && AttributeValue(tag.Attributes, "alias") == alias)
					return true;
			return false;
		}

		static string TypeName(string type) => type.Split(',')[0].Trim();

		static string EscapeText(string value)
		{
			foreach (var character in value)
				if (!XmlConvert.IsXmlChar(character) && !Char.IsSurrogate(character))
					throw new InvalidDataException("The text contains a character that a .resx file cannot hold.");
			return value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
		}
	}
}
