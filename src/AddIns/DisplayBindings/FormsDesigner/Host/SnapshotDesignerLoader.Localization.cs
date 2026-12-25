using System.ComponentModel;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

sealed partial class SnapshotDesignerLoader
{
	/// <summary>The value of an expression of the form's code as <paramref name="type"/>, or null when the loader cannot tell it.</summary>
	internal object? ValueOf(SyntaxNode expression, Type type)
	{
		var value = expression switch {
			ExpressionSyntax code => Evaluate(code),
			VbSyntax.ExpressionSyntax code => EvaluateVisualBasic(code),
			_ => null
		};
		return value == null ? null : ConvertValue(value, type);
	}

	/// <summary>The text under a key of the .resx files, where a language hides the default one.</summary>
	internal string? ResourceText(string key) => resources.TryGetValue(key, out var resource) ? resource.Value as string : null;

	/// <summary>Records what the designer has just written into <paramref name="fileName"/>, as if it had loaded it from there.</summary>
	internal void SetLocalized(IComponent component, string propertyName, string key, string text, string fileName)
	{
		resources[key] = new ResourceValue(text, fileName);
		localized[(component, propertyName)] = fileName;
		SetResourceOrigin(component, propertyName, new ResourceOrigin(fileName, key));
	}
}
