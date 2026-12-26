// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media.Imaging;

using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>
/// A brush property of the selected element, or the same one of several, for every designer whose objects implement
/// <see cref="IBrushEditorHost"/> and whose descriptors implement <see cref="IBrushProperty"/>.
/// </summary>
public sealed class BrushTarget
{
	readonly (IBrushEditorHost Host, IBrushProperty Property, string Name)[] parts;
	readonly object[] elements;

	BrushTarget(object[] elements, (IBrushEditorHost, IBrushProperty, string)[] parts) => (this.elements, this.parts) = (elements, parts);

	/// <summary>Null when the property is no brush that all selected elements can take.</summary>
	/// <param name="instance">The Properties pad's selected object.</param>
	public static BrushTarget? Of(object? instance, PropertyDescriptor? descriptor)
	{
		if (instance == null || descriptor == null) return null;
		var elements = instance is DesignerMultiPropertyAdapter several ? several.Targets.ToArray() : new[] { instance };
		var parts = new List<(IBrushEditorHost, IBrushProperty, string)>();
		foreach (var element in elements) {
			// The descriptor of several elements is a common one; each has its own behind it.
			var own = descriptor as IBrushProperty ?? TypeDescriptor.GetProperties(element).Find(descriptor.Name, false) as IBrushProperty;
			if (element is not IBrushEditorHost host || own == null) return null;
			// A dotted name is only shown without its dot.
			parts.Add((host, own, (own as IItemsCollectionPropertyName)?.PropertyName ?? descriptor.Name));
		}
		return parts.Count == 0 ? null : new BrushTarget(elements, parts.ToArray());
	}

	/// <summary>The names of the elements, which tell one selection from another.</summary>
	public string ElementNames => string.Join("|", elements.Select(element => TypeDescriptor.GetComponentName(element) ?? ""));
	/// <summary>What every selected element can take.</summary>
	public BrushKinds Kinds => parts.Aggregate(BrushKinds.All, (kinds, part) => kinds & part.Property.Kinds);
	/// <summary>Whether the selected elements have different brushes.</summary>
	public bool IsMixed => parts.Select(part => new BrushEditModel(part.Property.Brush).Text).Distinct().Skip(1).Any();
	public BitmapSource? DesignFrame => (elements[0] as IDesignFrameSource)?.DesignFrame;

	/// <summary>A model of the brush; of no brush when the elements differ.</summary>
	public BrushEditModel CreateModel() => new(IsMixed ? null : parts[0].Property.Brush, Common(part => part.BrushResourceKeys),
		(elements[0] as IImageSourceCandidates)?.ImageSourceCandidates, Common(part => part.ColorResourceKeys), parts[0].Property.NamedColors);

	IReadOnlyList<string> Common(Func<IBrushProperty, IReadOnlyList<string>> keys)
		=> parts.Skip(1).Aggregate((IEnumerable<string>)keys(parts[0].Property), (common, part) => common.Intersect(keys(part.Property))).ToArray();

	public void Commit(DesignerBrushInfo brush)
	{
		using var group = new DesignerMultiPropertyAdapter(elements).BeginGroup();
		foreach (var part in parts) part.Host.SetBrush(part.Name, brush);
	}
}
