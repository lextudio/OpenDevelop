using System.Collections;
using System.ComponentModel;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>A property of an object that a component has, such as <c>FlatAppearance.BorderSize</c> of a button. It has that name in the
/// Properties pad and in the code, and works on the component like the component's own properties.</summary>
sealed class PartProperty(PropertyDescriptor part, PropertyDescriptor property)
	: PropertyDescriptor(part.Name + "." + property.Name, property.Attributes.Cast<Attribute>().ToArray())
{
	/// <summary>What can be set of the object that a property gives: one that the code sets piece by piece, never as a whole. Collections
	/// have editors, and a component has rows of its own.</summary>
	internal static IEnumerable<PropertyDescriptor> Of(IComponent component, PropertyDescriptor part)
	{
		if (part.PropertyType.IsValueType || part.SerializationVisibility != DesignerSerializationVisibility.Content || !part.IsBrowsable
			|| typeof(IComponent).IsAssignableFrom(part.PropertyType) || typeof(IEnumerable).IsAssignableFrom(part.PropertyType))
			return [];
		object? value;
		try { value = part.GetValue(component); }
		catch { return []; }
		return value == null ? [] : TypeDescriptor.GetProperties(value).Cast<PropertyDescriptor>()
			.Where(property => property is { IsBrowsable: true, IsReadOnly: false }).Select(property => new PartProperty(part, property));
	}

	object Owner(object? component) => part.GetValue(component) ?? throw new InvalidOperationException($"There is no {part.Name}.");

	public override Type ComponentType => part.ComponentType;
	public override Type PropertyType => property.PropertyType;
	public override bool IsReadOnly => property.IsReadOnly;
	public override TypeConverter Converter => property.Converter;
	public override string DisplayName => property.DisplayName;
	public override object? GetValue(object? component) => property.GetValue(Owner(component));
	public override void SetValue(object? component, object? value) => property.SetValue(Owner(component), value);
	public override bool CanResetValue(object component) => property.CanResetValue(Owner(component));
	public override void ResetValue(object component) => property.ResetValue(Owner(component));
	public override bool ShouldSerializeValue(object component) => property.ShouldSerializeValue(Owner(component));
}
