using System.Collections;
using System.ComponentModel;
using System.Windows.Forms;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>A property of an object that a component has, such as <c>FlatAppearance.BorderSize</c> of a button. It has that name in the
/// Properties pad and in the code, and works on the component like the component's own properties.</summary>
sealed class PartProperty(PropertyDescriptor part, PropertyDescriptor property)
	: PropertyDescriptor(part.Name + "." + property.Name, property.Attributes.Cast<Attribute>().ToArray())
{
	/// <summary>What can be set of the object that a property gives: one that the code sets piece by piece, never as a whole. Collections
	/// have editors, and a component has rows of its own. The style of cells can be set as a whole, too; the code of Visual Studio does that.</summary>
	internal static IEnumerable<PropertyDescriptor> Of(IComponent component, PropertyDescriptor part)
	{
		if (part.PropertyType.IsValueType || part.SerializationVisibility != DesignerSerializationVisibility.Content && !IsCellStyle(part) || !part.IsBrowsable
			|| typeof(IComponent).IsAssignableFrom(part.PropertyType) || typeof(IEnumerable).IsAssignableFrom(part.PropertyType))
			return [];
		object? value;
		try { value = part.GetValue(component); }
		catch { return []; }
		return value == null ? [] : TypeDescriptor.GetProperties(value).Cast<PropertyDescriptor>()
			.Where(property => property is { IsBrowsable: true, IsReadOnly: false }).Select(property => new PartProperty(part, property))
			// The template for the rows of a grid has a style of its own.
			.SelectMany(property => IsCellStyle(property) ? Of(component, property).Prepend(property) : [property]);
	}

	static bool IsCellStyle(PropertyDescriptor property) => property.PropertyType == typeof(DataGridViewCellStyle);

	/// <summary>The property that gives the style of cells which this one belongs to, or null.</summary>
	public PropertyDescriptor? CellStyle => IsCellStyle(part) ? part : null;

	void Change(object? component, Action<object> change)
	{
		var owner = Owner(component);
		change(owner);
		// A grid whose own style leaves something open gives a copy with the defaults filled in.
		if (IsCellStyle(part)) part.SetValue(component, owner);
	}

	object Owner(object? component) => part.GetValue(component) ?? throw new InvalidOperationException($"There is no {part.Name}.");

	public override Type ComponentType => part.ComponentType;
	public override Type PropertyType => property.PropertyType;
	public override bool IsReadOnly => property.IsReadOnly;
	public override TypeConverter Converter => property.Converter;
	public override string DisplayName => property.DisplayName;
	public override object? GetValue(object? component) => property.GetValue(Owner(component));
	public override void SetValue(object? component, object? value) => Change(component, owner => property.SetValue(owner, value));
	public override bool CanResetValue(object component) => property.CanResetValue(Owner(component));
	public override void ResetValue(object component) => Change(component, property.ResetValue);
	public override bool ShouldSerializeValue(object component) => property.ShouldSerializeValue(Owner(component));
}
