// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>What a property contributes to the font editor of the Properties pad.</summary>
public enum TextPart
{
	/// <summary>The name of the family.</summary>
	Family,
	/// <summary>A number of device-independent pixels.</summary>
	Size,
	Bold,
	Italic,
	Underline,
	Strikeout,
	/// <summary>All of the above in one text, as <see cref="FontValue"/> reads it.</summary>
	Font
}

/// <summary>
/// Put on a property descriptor, makes the Properties pad edit that property in the font editor of its category, which stands
/// in place of the property's row. This is all the pad knows of a font: it compares no property names, so a designer whose
/// framework spells a font in its own way says so here, and one that says nothing keeps its rows. A category gets the editor
/// when it has a <see cref="TextPart.Font"/>, or a <see cref="TextPart.Family"/> and a <see cref="TextPart.Size"/>. Several
/// selected elements share the marks of the first one.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class TextPartAttribute : Attribute
{
	public TextPartAttribute(TextPart part, string on = "", string off = "") => (Part, On, Off) = (part, on, off);

	public TextPart Part { get; }
	/// <summary>The value of a style that is on, for instance "Bold". It counts as on with this value only.</summary>
	public string On { get; }
	/// <summary>The value that switches a style off, for instance "Normal".</summary>
	public string Off { get; }
}
