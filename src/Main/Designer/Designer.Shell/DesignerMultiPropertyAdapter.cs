using System.ComponentModel;
using System.ComponentModel.Design;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Shell;

/// <summary>WinForms-style common-property view over an ordered group of backend property adapters.</summary>
public sealed class DesignerMultiPropertyAdapter : ICustomTypeDescriptor, IEventBindingHost, IGroupedEdits
{
	readonly object[] targets;
	public DesignerMultiPropertyAdapter(IEnumerable<object> targets) => this.targets = targets?.Where(target => target != null).ToArray() ?? Array.Empty<object>();
	public IReadOnlyList<object> Targets => targets;

	/// <summary>What the Properties pad shows for these objects: nothing, the only one, or what several have in common.</summary>
	public static object? ForSelection(object[]? objects)
		=> objects?.Where(item => item != null).ToArray() switch {
			null or [] => null,
			[var single] => single,
			var several => new DesignerMultiPropertyAdapter(several)
		};

	/// <summary>The selected objects belong to one designer. One that runs in the IDE itself, as that of the reports, makes one undo step
	/// of a transaction.</summary>
	public IDisposable? BeginGroup()
	{
		if (targets.OfType<IGroupedEdits>().FirstOrDefault() is { } designer) return designer.BeginGroup();
		var host = targets.OfType<IComponent>().FirstOrDefault()?.Site?.GetService(typeof(IDesignerHost)) as IDesignerHost;
		return host?.CreateTransaction(GetClassName()) is { } transaction ? new TransactionGroup(transaction) : null;
	}

	/// <summary>An edit that fails has put the old values back by itself, so the transaction is always committed.</summary>
	sealed class TransactionGroup(DesignerTransaction transaction) : IDisposable
	{
		public void Dispose() => transaction.Commit();
	}

	public bool IsMixed(string propertyName)
	{
		var property = GetProperties().Find(propertyName, false);
		return property != null && property.GetValue(this) == null
			&& targets.Select(target => TypeDescriptor.GetProperties(target).Find(propertyName, false)?.GetValue(target)).Distinct().Skip(1).Any();
	}

	public PropertyDescriptorCollection GetProperties()
	{
		if (targets.Length == 0) return PropertyDescriptorCollection.Empty;
		var maps = targets.Select(target => TypeDescriptor.GetProperties(target).Cast<PropertyDescriptor>().ToDictionary(property => property.Name, StringComparer.Ordinal)).ToArray();
		// A name, for example, belongs to one object only.
		var properties = maps[0].Values.Where(first => !first.Attributes.Contains(MergablePropertyAttribute.No) && maps.Skip(1).All(map => map.TryGetValue(first.Name, out var other) && other.PropertyType == first.PropertyType))
			.Select(first => (PropertyDescriptor)new MultiPropertyDescriptor(targets, maps.Select(map => map[first.Name]).ToArray())).ToArray();
		return new PropertyDescriptorCollection(properties, true);
	}

	/// <summary>The value that each object has.</summary>
	public IReadOnlyList<object?> GetValues(string propertyName) => Find(propertyName).Values;

	/// <summary>Gives each object a value of its own, as one edit. Null leaves an object as it is.</summary>
	public void SetValues(string propertyName, IReadOnlyList<object?> values) => Find(propertyName).SetValues(this, values);

	MultiPropertyDescriptor Find(string propertyName)
		=> GetProperties().Find(propertyName, false) as MultiPropertyDescriptor ?? throw new ArgumentException("Not a common property: " + propertyName);

	public PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();
	public AttributeCollection GetAttributes() => AttributeCollection.Empty;
	public string GetClassName() => targets.Length == 0 ? "Selection" : $"{targets.Length} selected objects";
	// The Properties pad shows it beside the class name, which says it all.
	public string GetComponentName() => "";
	public TypeConverter? GetConverter() => null;
	public EventDescriptor? GetDefaultEvent() => null;
	public PropertyDescriptor? GetDefaultProperty() => null;
	public object? GetEditor(Type editorBaseType) => null;
	public EventDescriptorCollection GetEvents()
	{
		if (targets.Length == 0) return EventDescriptorCollection.Empty;
		var maps = targets.Select(target => TypeDescriptor.GetEvents(target).Cast<EventDescriptor>().ToDictionary(item => item.Name, StringComparer.Ordinal)).ToArray();
		return new EventDescriptorCollection(maps[0].Values.Where(first => maps.Skip(1).All(map => map.TryGetValue(first.Name, out var other) && other.EventType == first.EventType)).ToArray(), true);
	}
	public EventDescriptorCollection GetEvents(Attribute[]? attributes) => GetEvents();
	public object GetPropertyOwner(PropertyDescriptor? pd) => this;
	// The Properties pad shows it as the value of a row that opens.
	public override string ToString() => "";
	void IEventBindingHost.BindEvent(string eventName)
	{
		var hosts = targets.OfType<IEventBindingHost>().ToArray();
		if (hosts.Length != targets.Length)
			throw new InvalidOperationException("Every selected object must support event binding.");
		using var group = BeginGroup();
		foreach (var target in hosts)
			target.BindEvent(eventName);
	}

	/// <summary>The list of values that the first object's property has. A converter asks the property it is called for, and does not know
	/// the one that stands for several.</summary>
	sealed class FirstObjectConverter(PropertyDescriptor property, object target) : TypeConverter, ITypeDescriptorContext
	{
		readonly TypeConverter converter = property.Converter;

		public bool HasValues => converter.GetStandardValuesSupported(this);
		public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => HasValues;
		public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => converter.GetStandardValuesExclusive(this);
		public override StandardValuesCollection? GetStandardValues(ITypeDescriptorContext? context) => converter.GetStandardValues(this);
		public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => converter.CanConvertFrom(this, sourceType);
		public override bool CanConvertTo(ITypeDescriptorContext? context, Type? destinationType) => converter.CanConvertTo(this, destinationType);
		public override object? ConvertFrom(ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object value) => converter.ConvertFrom(this, culture, value);
		public override object? ConvertTo(ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object? value, Type destinationType)
			=> converter.ConvertTo(this, culture, value, destinationType);

		IContainer? ITypeDescriptorContext.Container => null;
		object? ITypeDescriptorContext.Instance => target;
		PropertyDescriptor? ITypeDescriptorContext.PropertyDescriptor => property;
		void ITypeDescriptorContext.OnComponentChanged() { }
		bool ITypeDescriptorContext.OnComponentChanging() => true;
		object? IServiceProvider.GetService(Type serviceType) => null;
	}

	sealed class MultiPropertyDescriptor : PropertyDescriptor
	{
		readonly object[] targets; readonly PropertyDescriptor[] properties;
		public MultiPropertyDescriptor(object[] targets, PropertyDescriptor[] properties) : base(properties[0]) { this.targets = targets; this.properties = properties; }
		public override Type ComponentType => typeof(DesignerMultiPropertyAdapter);
		// The name can be another one, as Grid_Column of Grid.Column.
		public override string DisplayName => properties[0].DisplayName;
		public object?[] Values => properties.Select((property, index) => property.GetValue(targets[index])).ToArray();
		public override Type PropertyType => properties[0].PropertyType;
		public override bool IsReadOnly => properties.Any(property => property.IsReadOnly);
		public override TypeConverter Converter => new FirstObjectConverter(properties[0], targets[0]) is { HasValues: true } converter ? converter : base.Converter;
		public override bool CanResetValue(object component) => !IsReadOnly && Enumerable.Range(0, properties.Length).All(index => properties[index].CanResetValue(targets[index]));
		public override object? GetValue(object? component)
		{
			var values = Values;
			// Objects with properties of their own, such as the FlatAppearance of two buttons, are shown together as well.
			if (values.All(value => value is ICustomTypeDescriptor)) return new DesignerMultiPropertyAdapter(values!);
			return values.All(value => Equals(value, values[0])) ? values[0] : null;
		}
		public override void ResetValue(object component) => ApplyAtomically(component, (property, index) => property.ResetValue(targets[index]));
		public override void SetValue(object? component, object? value) { if (!IsReadOnly) ApplyAtomically(component, (property, index) => property.SetValue(targets[index], value)); }
		public void SetValues(object component, IReadOnlyList<object?> values)
			=> ApplyAtomically(component, (property, index) => { if (values[index] is { } value) property.SetValue(targets[index], value); });
		public override bool ShouldSerializeValue(object component) => properties.Where((property, index) => property.ShouldSerializeValue(targets[index])).Any();
		void ApplyAtomically(object? component, Action<PropertyDescriptor, int> apply)
		{
			var oldValues = Values;
			var applied = 0;
			using var group = new DesignerMultiPropertyAdapter(targets).BeginGroup();
			try {
				for (; applied < targets.Length; applied++) apply(properties[applied], applied);
			} catch {
				for (var index = applied - 1; index >= 0; index--)
					try { properties[index].SetValue(targets[index], oldValues[index]); } catch { }
				throw;
			}
			OnValueChanged(component, EventArgs.Empty);
		}
	}
}
