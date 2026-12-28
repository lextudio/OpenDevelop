using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	/// <summary>
	/// Brings the code that WPF's markup compiler wrote for a XAML file (MainWindow.g.cs, .g.vb) up to the XAML of now, or
	/// makes it when there was no build yet. For the analysis only: nothing of it goes to disk or into a program.
	/// </summary>
	static class XamlGeneratedCode
	{
		static readonly Regex CSharpField = new(@"^(?<before>(?:[ \t]*\[[^\r\n]*\]\r?\n)?[ \t]*(?:internal|public|private|protected internal|protected) )(?<type>[\w.:]+) (?<name>@?\w+);",
			RegexOptions.Multiline | RegexOptions.CultureInvariant);
		static readonly Regex VisualBasicField = new(@"^(?<before>(?:[ \t]*<[^\r\n]*>[ \t]*_?[ \t]*\r?\n)?[ \t]*(?:Friend|Public|Private|Protected Friend|Protected) WithEvents )(?<name>\w+|\[\w+\]) As (?<type>[\w.]+)",
			RegexOptions.Multiline | RegexOptions.CultureInvariant);
		static readonly Regex Loaded = new(@"^[ \t]*(?=(?:private bool _contentLoaded;|Private _contentLoaded As Boolean))", RegexOptions.Multiline | RegexOptions.CultureInvariant);

		/// <param name="generated">The text of the last build; null without one.</param>
		/// <param name="typeOf">The full name of the type of an element (XML namespace, name); null when it is not known.</param>
		/// <returns>The new text, or <paramref name="generated"/> when it needs no change.</returns>
		public static string? Update(string? generated, XamlCodeNames xaml, bool visualBasic, Func<string, string, string?> typeOf)
		{
			// The class of the application has no fields, and its Main comes with the build.
			if (xaml.ClassName.Length == 0 || xaml.RootElement == "Application")
				return generated;
			if (generated == null || !Loaded.IsMatch(generated))
				return generated == null ? Create(xaml, visualBasic, typeOf) : generated;

			var wanted = xaml.Names.ToDictionary(name => name.Name, StringComparer.Ordinal);
			var text = (visualBasic ? VisualBasicField : CSharpField).Replace(generated, field => {
				var name = field.Groups["name"].Value.Trim('@', '[', ']');
				if (name == "_contentLoaded")
					return field.Value;
				if (!wanted.Remove(name, out var element))
					// The lines stay: #line and a breakpoint count them.
					return string.Concat(Enumerable.Repeat("\r\n", field.Value.Count(c => c == '\n')));
				var type = typeOf(element.Namespace, element.Element);
				var known = field.Groups["type"].Value;
				return type == null || type == known || known.EndsWith("." + element.Element, StringComparison.Ordinal) ? field.Value
					: visualBasic ? field.Groups["before"].Value + field.Groups["name"].Value + " As " + type
					: field.Groups["before"].Value + type + " " + field.Groups["name"].Value + ";";
			});
			if (wanted.Count == 0)
				return text;
			return Loaded.Replace(text, visualBasic ? Fields(wanted.Values, true, typeOf) : Fields(wanted.Values, false, typeOf), 1);
		}

		static string Fields(IEnumerable<XamlCodeName> names, bool visualBasic, Func<string, string, string?> typeOf)
		{
			var text = new StringBuilder();
			foreach (var name in names) {
				var type = typeOf(name.Namespace, name.Element);
				if (visualBasic) {
					var modifier = name.Modifier switch { "public" => "Public", "private" => "Private", "protected" => "Protected", _ => "Friend" };
					text.Append(modifier).Append(type == null ? " [" : " WithEvents [").Append(name.Name).Append("] As ").Append(type ?? "Object").Append("\r\n");
				} else {
					var modifier = name.Modifier is "public" or "private" or "protected" ? name.Modifier : "internal";
					// dynamic: better no error than a false one about a type that is not known here.
					text.Append(modifier).Append(' ').Append(type == null ? "dynamic" : "global::" + type).Append(" @").Append(name.Name).Append("; ");
				}
			}
			return text.ToString();
		}

		static string Create(XamlCodeNames xaml, bool visualBasic, Func<string, string, string?> typeOf)
		{
			int dot = xaml.ClassName.LastIndexOf('.');
			var space = dot < 0 ? null : xaml.ClassName.Substring(0, dot);
			var name = xaml.ClassName.Substring(dot + 1);
			var root = xaml.IsGenericRoot ? null : typeOf(xaml.RootNamespace, xaml.RootElement);
			var fields = Fields(xaml.Names, visualBasic, typeOf);
			if (visualBasic)
				return (space == null ? "" : "Namespace " + space + "\r\n") + "Partial Class " + name + "\r\n" + (root == null ? "" : "Inherits " + root + "\r\n")
					+ fields + "Public Sub InitializeComponent()\r\nEnd Sub\r\nEnd Class\r\n" + (space == null ? "" : "End Namespace\r\n");
			return (space == null ? "" : "namespace " + space + " { ") + "partial class " + name + (root == null ? "" : " : global::" + root)
				+ " { " + fields + "public void InitializeComponent() { } }" + (space == null ? "" : " }") + "\r\n";
		}
	}
}
