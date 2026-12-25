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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>
	/// The class that Visual Studio generates for a project's resources (<c>Properties.Resources</c>, <c>My.Resources</c>) or settings
	/// (<c>Properties.Settings</c>, <c>My.MySettings</c>), read from its source. The class is internal and may not be built yet, so the
	/// designer takes the values from the .resx file and from the defaults in the code, and runs nothing of the project.
	/// </summary>
	internal sealed class ProjectResourceClass
	{
		/// <summary>The .resx or .settings file.</summary>
		public string FileName { get; private set; } = "";
		/// <summary>The name with its namespace as the file spells it; Visual Basic leaves out the project's root namespace.</summary>
		public string ClassName { get; private set; } = "";
		public bool IsVisualBasic { get; private set; }
		/// <summary>What stands between the class and a member: nothing, or <c>Default</c> for settings.</summary>
		public bool IsSettings { get; private set; }
		/// <summary>The key in the .resx of each property, which differs when the key is no identifier.</summary>
		public IReadOnlyDictionary<string, string> Keys => keys;
		/// <summary>The type and the default of each setting, as text.</summary>
		public IReadOnlyDictionary<string, (string TypeName, string Text)> Defaults => defaults;

		readonly Dictionary<string, string> keys = new Dictionary<string, string>(StringComparer.Ordinal);
		readonly Dictionary<string, (string TypeName, string Text)> defaults = new Dictionary<string, (string TypeName, string Text)>(StringComparer.Ordinal);

		/// <summary>Reads the generated code of <paramref name="fileName"/>, or gives null when it is something else, such as a form.</summary>
		public static ProjectResourceClass? Read(string fileName, string generatedCode, bool visualBasic)
		{
			var result = new ProjectResourceClass { FileName = fileName, IsVisualBasic = visualBasic, IsSettings = Path.GetExtension(fileName).Equals(".settings", StringComparison.OrdinalIgnoreCase) };
			var root = (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(generatedCode) : CSharpSyntaxTree.ParseText(generatedCode)).GetRoot();
			foreach (var node in root.DescendantNodes()) {
				var (name, type, attributes) = node switch {
					PropertyDeclarationSyntax property => (property.Identifier.ValueText, property.Type.ToString(), property.AttributeLists.SelectMany(list => list.Attributes)
						.Select(attribute => (attribute.Name.ToString(), attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression as SyntaxNode))),
					VbSyntax.PropertyStatementSyntax property => (property.Identifier.ValueText, (property.AsClause as VbSyntax.SimpleAsClauseSyntax)?.Type.ToString() ?? "",
						property.AttributeLists.SelectMany(list => list.Attributes)
						.Select(attribute => (attribute.Name.ToString(), attribute.ArgumentList?.Arguments.OfType<VbSyntax.SimpleArgumentSyntax>().FirstOrDefault()?.Expression as SyntaxNode))),
					_ => ("", "", Enumerable.Empty<(string, SyntaxNode?)>())
				};
				if (name.Length == 0) continue;
				if (result.IsSettings) {
					var given = attributes.FirstOrDefault(attribute => attribute.Item1.EndsWith("DefaultSettingValueAttribute", StringComparison.Ordinal) || attribute.Item1.EndsWith("DefaultSettingValue", StringComparison.Ordinal));
					if (Literal(given.Item2) is not { } text) continue;
					result.defaults[name] = (WithoutGlobal(type), text);
				} else {
					var body = node is VbSyntax.PropertyStatementSyntax ? node.Parent! : node;
					var key = body.DescendantNodes().Select(call => call switch {
						InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetObject" or "GetString" } } csharp => Literal(csharp.ArgumentList.Arguments.FirstOrDefault()?.Expression),
						VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetObject" or "GetString" } } basic
							=> Literal((basic.ArgumentList?.Arguments.FirstOrDefault() as VbSyntax.SimpleArgumentSyntax)?.Expression),
						_ => null
					}).FirstOrDefault(found => found != null);
					if (key == null) continue;
					result.keys[name] = key;
				}
				if (result.ClassName.Length == 0) result.ClassName = NameOfClass(node);
			}
			return result.ClassName.Length == 0 ? null : result;
		}

		static string? Literal(SyntaxNode? expression) => expression switch {
			LiteralExpressionSyntax literal => literal.Token.Value as string,
			VbSyntax.LiteralExpressionSyntax literal => literal.Token.Value as string,
			_ => null
		};

		static string NameOfClass(SyntaxNode member) => string.Join(".", member.Ancestors().Select(node => node switch {
			TypeDeclarationSyntax type => type.Identifier.ValueText,
			BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
			VbSyntax.TypeBlockSyntax type => type.BlockStatement.Identifier.ValueText,
			VbSyntax.NamespaceBlockSyntax space => WithoutGlobal(space.NamespaceStatement.Name.ToString()),
			_ => null
		}).Where(name => name != null).Reverse());

		static string WithoutGlobal(string name) => name.StartsWith("global::", StringComparison.Ordinal) ? name.Substring(8)
			: name.StartsWith("Global.", StringComparison.OrdinalIgnoreCase) ? name.Substring(7) : name;

		/// <summary>The property that an expression such as <c>global::App.Properties.Resources.logo</c> reads, or null.</summary>
		public string? MemberOf(string expression)
		{
			var comparison = IsVisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			var name = WithoutGlobal(expression);
			var dot = name.LastIndexOf('.');
			if (dot < 0) return null;
			var owner = name.Substring(0, dot);
			var member = (IsSettings ? (IEnumerable<string>)defaults.Keys : keys.Keys).FirstOrDefault(item => item.Equals(name.Substring(dot + 1), comparison));
			if (member == null) return null;
			if (IsSettings) {
				if (!owner.EndsWith(".Default", comparison)) return null;
				owner = owner.Substring(0, owner.Length - ".Default".Length);
			}
			if (Ends(ClassName, owner)) return member;
			// Visual Basic: the project's root namespace comes before the name in the file, and My.Resources.logo leaves out the module.
			return IsVisualBasic && (Ends(owner, ClassName) || !IsSettings && ClassName.LastIndexOf('.') is > 0 and var end && Ends(owner, ClassName.Substring(0, end))) ? member : null;

			bool Ends(string longer, string shorter) => longer.Equals(shorter, comparison) || longer.EndsWith("." + shorter, comparison);
		}
	}

	/// <summary>An image of the project's resources, and the expression that reads it.</summary>
	internal sealed record ProjectImage(string Name, string FileName, byte[] Bytes, string Expression);

	/// <summary>The values of the project's resources and settings that the code of a form names.</summary>
	internal static class ProjectResourceValues
	{
		/// <summary>The host refuses a document of more than 16 MiB; the rest of it needs its room too.</summary>
		const long MaxBytes = 8L * 1024 * 1024;

		/// <summary>Each file as a .resx that has only the values in use, each under the expression that reads it. Values that are in files of
		/// their own (<c>ResXFileRef</c>) are in it.</summary>
		public static IEnumerable<(string FileName, byte[] Resx)> Collect(string designerCode, bool visualBasic, IEnumerable<ProjectResourceClass> classes, Func<string, byte[]> read)
		{
			var root = (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(designerCode) : CSharpSyntaxTree.ParseText(designerCode)).GetRoot();
			var expressions = root.DescendantNodes().Where(node => node is MemberAccessExpressionSyntax or VbSyntax.MemberAccessExpressionSyntax)
				.Select(node => node.ToString()).Distinct(StringComparer.Ordinal).ToList();
			var room = MaxBytes;
			foreach (var type in classes) {
				var used = expressions.Select(expression => (Expression: expression, Member: type.MemberOf(expression))).Where(item => item.Member != null).ToList();
				if (used.Count == 0) continue;
				var entries = type.IsSettings
					? used.Select(item => Entry(item.Expression, type.Defaults[item.Member!].TypeName, type.Defaults[item.Member!].Text)).ToList()
					: Entries(type, used.Select(item => (item.Expression, item.Member!)), read).Select(item => item.Entry).ToList();
				entries.RemoveAll(entry => (room -= entry.Value.Length) < 0);
				if (entries.Count > 0)
					yield return (type.FileName, Encoding.UTF8.GetBytes(new XElement("root", entries).ToString(SaveOptions.DisableFormatting)));
			}
		}

		/// <summary>The images that a property of the given type can show, with the expression that reads each one.</summary>
		public static IEnumerable<ProjectImage> Images(ProjectResourceClass type, string propertyTypeName, string rootNamespace, Func<string, byte[]> read)
		{
			var icons = propertyTypeName == "System.Drawing.Icon";
			foreach (var (member, item) in Entries(type, type.Keys.Keys.Select(member => (member, member)), read).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)) {
				var typeName = ((string?)item.Attribute("type") ?? "").Split(',')[0];
				if (item.Attribute("mimetype") == null || (icons ? typeName != "System.Drawing.Icon" : typeName is not ("System.Drawing.Bitmap" or "System.Drawing.Image"))) continue;
				byte[] bytes;
				try { bytes = Convert.FromBase64String(item.Element("value")!.Value); }
				catch (FormatException) { continue; }
				yield return new ProjectImage(member, Path.GetFileName(type.FileName), bytes, type.IsVisualBasic
					? "Global." + (string.IsNullOrEmpty(rootNamespace) ? "" : rootNamespace + ".") + type.ClassName + "." + member
					: "global::" + type.ClassName + "." + member);
			}
		}

		/// <summary>The entries of the .resx for the given members, each under its own name and with its bytes in it.</summary>
		static List<(string Name, XElement Entry)> Entries(ProjectResourceClass type, IEnumerable<(string Name, string Member)> wanted, Func<string, byte[]> read)
		{
			Dictionary<string, XElement> data;
			try {
				using var stream = new MemoryStream(read(type.FileName));
				data = (XDocument.Load(stream).Root?.Elements("data") ?? Enumerable.Empty<XElement>())
					.GroupBy(item => (string?)item.Attribute("name") ?? "", StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException) {
				return new List<(string, XElement)>();
			}
			return wanted.Select(item => (item.Name, Entry: data.TryGetValue(type.Keys[item.Member], out var found) ? Resolve(item.Name, found, type.FileName, read) : null))
				.Where(item => item.Entry != null).Select(item => (item.Name, item.Entry!)).ToList();
		}

		static XElement Entry(string name, string? typeName, string text, bool binary = false)
		{
			var result = new XElement("data", new XAttribute("name", name), new XElement("value", text));
			if (!string.IsNullOrEmpty(typeName)) result.Add(new XAttribute("type", typeName));
			if (binary) result.Add(new XAttribute("mimetype", "application/x-microsoft.net.object.bytearray.base64"));
			return result;
		}

		static XElement? Resolve(string name, XElement data, string resxFile, Func<string, byte[]> read)
		{
			var typeName = (string?)data.Attribute("type") ?? "";
			var text = data.Element("value")?.Value ?? "";
			if (!typeName.StartsWith("System.Resources.ResXFileRef", StringComparison.Ordinal))
				return Entry(name, typeName, text, ((string?)data.Attribute("mimetype") ?? "").Contains("bytearray", StringComparison.Ordinal));
			// path;type;encoding, where a path with a semicolon is in quotes.
			var quoted = text.StartsWith("\"", StringComparison.Ordinal) ? text.IndexOf('"', 1) : -1;
			var path = quoted > 0 ? text.Substring(1, quoted - 1) : text.Split(';')[0];
			var rest = text.Substring(quoted > 0 ? quoted + 1 : path.Length).TrimStart(';').Split(';');
			var referenced = rest[0].Split(',')[0].Trim();
			if (referenced is not ("System.Drawing.Bitmap" or "System.Drawing.Image" or "System.Drawing.Icon" or "System.String")) return null;
			try {
				var bytes = read(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(resxFile) ?? "", path.Trim().Replace('\\', Path.DirectorySeparatorChar))));
				if (referenced != "System.String") return Entry(name, referenced, Convert.ToBase64String(bytes), binary: true);
				using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
				return Entry(name, null, reader.ReadToEnd());
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
				return null;
			}
		}
	}
}
