using System.ComponentModel;
using System.IO;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// Values of the project's own resources and settings, such as <c>global::App.Properties.Resources.logo</c>. The generated classes are
/// internal and need not be built, so the IDE sends the values that the form's code names: a file of the kind
/// <see cref="ProjectResourceKind"/> is a .resx whose keys are the expressions as the code spells them.
/// </summary>
sealed partial class SnapshotDesignerLoader
{
	internal const string ProjectResourceKind = "ProjectResource";

	readonly Dictionary<string, ResourceValue> projectValues = new(StringComparer.Ordinal);

	void LoadProjectValues()
	{
		foreach (var file in snapshot.Files.Where(item => item.Kind == ProjectResourceKind && !String.IsNullOrEmpty(item.Base64))) {
			using var stream = new MemoryStream(Convert.FromBase64String(file.Base64));
			foreach (var data in XDocument.Load(stream).Root?.Elements("data") ?? []) {
				// A value that cannot be read leaves its property as it is, like any other value the loader does not know.
				try {
					if ((string?)data.Attribute("name") is { } name && ReadResource(data) is { } value && Typed(value, data) is { } typed)
						projectValues[name] = new ResourceValue(typed, file.FileName);
				} catch (Exception exception) {
					Console.Error.WriteLine($"design-host: the project resource {(string?)data.Attribute("name")} cannot be read: {exception.Message}");
				}
			}
		}
	}

	/// <summary>A setting has its type in the generated code: a colour or a number is text in the file.</summary>
	object? Typed(object value, XElement data)
	{
		var typeName = ((string?)data.Attribute("type") ?? "").Split(',')[0].Trim();
		if (value is not string text || typeName.Length == 0 || ResolveType(typeName) is not { } type || type == typeof(string))
			return value;
		var converter = TypeDescriptor.GetConverter(type);
		return converter.CanConvertFrom(typeof(string)) ? converter.ConvertFromInvariantString(text) : null;
	}

	/// <summary>The value and the file of an expression that reads a project resource or setting.</summary>
	bool TryGetProjectValue(SyntaxNode expression, out ResourceValue value)
	{
		value = null!;
		return projectValues.Count > 0 && projectValues.TryGetValue(expression.ToString(), out value!);
	}
}
