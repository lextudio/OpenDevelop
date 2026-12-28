#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>Reads Apple's XML property lists: a dictionary, a list, a string, a bool, a date or bytes.</summary>
	static class PropertyList
	{
		public static object? Parse(string xml)
		{
			// The document type names a file at apple.com, which must not be fetched
			using var reader = XmlReader.Create(new System.IO.StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
			return XDocument.Load(reader).Root?.Elements().FirstOrDefault() is { } value ? Read(value) : null;
		}

		/// <summary>The property list that a signed file, such as a provisioning profile, holds in one piece; null without one.</summary>
		public static object? ParseSigned(byte[] file)
		{
			int start = file.AsSpan().IndexOf("<?xml"u8);
			int end = file.AsSpan().LastIndexOf("</plist>"u8);
			return start < 0 || end < start ? null : Parse(Encoding.UTF8.GetString(file, start, end - start + "</plist>".Length));
		}

		static object? Read(XElement element)
		{
			switch (element.Name.LocalName) {
				case "dict":
					var values = new Dictionary<string, object?>();
					string? key = null;
					foreach (var child in element.Elements()) {
						if (child.Name.LocalName == "key")
							key = child.Value;
						else if (key != null)
							values[key] = Read(child);
					}
					return values;
				case "array":
					return element.Elements().Select(Read).ToList();
				case "true":
					return true;
				case "false":
					return false;
				case "date":
					return DateTimeOffset.TryParse(element.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
				case "data":
					return Convert.FromBase64String(element.Value);
				default:
					return element.Value;
			}
		}

		public static T? Get<T>(object? dictionary, string key) where T : class => (dictionary as Dictionary<string, object?>)?.GetValueOrDefault(key) as T;

		public static T Get<T>(object? dictionary, string key, T otherwise) where T : struct => (dictionary as Dictionary<string, object?>)?.GetValueOrDefault(key) is T value ? value : otherwise;

		public static IEnumerable<object?> List(object? dictionary, string key) => Get<List<object?>>(dictionary, key) ?? Enumerable.Empty<object?>();
	}
}
