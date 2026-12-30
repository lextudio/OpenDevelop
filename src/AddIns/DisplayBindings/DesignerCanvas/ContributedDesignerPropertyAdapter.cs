// The Properties pad's view of one element of a contributed designer, built only from what the host published on
// the element's tree node (DesignerElementNode.Properties and Events). There is no per-framework adapter: the host
// owns the property set, its kinds and allowed values.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

public sealed class ContributedDesignerPropertyAdapter : ICustomTypeDescriptor, IPropertyGridEventSource, IEventBindingHost, IItemsCollectionEditorHost
{
	readonly DesignerElementNode node;
	readonly Func<string, string, Task<bool>> set;
	readonly Func<string, string, Task<bool>> setEvent;
	readonly Func<string, Task<bool>>? reset;
	readonly Func<string, IReadOnlyList<DesignerCollectionItemEdit>, Task<bool>>? setItems;
	readonly Action? refused;
	readonly Action<string>? goToHandler;
	readonly Func<string, Task<IReadOnlyList<string>>>? loadSuggestions;
	PropertyDescriptorCollection? properties;

	public ContributedDesignerPropertyAdapter(DesignerElementNode node, Func<string, string, Task<bool>> set, Func<string, string, Task<bool>> setEvent, Func<string, Task<bool>>? reset,
		Func<string, IReadOnlyList<DesignerCollectionItemEdit>, Task<bool>>? setItems = null, Action<string>? goToHandler = null,
		Func<string, Task<IReadOnlyList<string>>>? loadSuggestions = null, Action? refused = null)
	{
		this.node = node ?? throw new ArgumentNullException(nameof(node));
		this.set = set ?? throw new ArgumentNullException(nameof(set));
		this.setEvent = setEvent ?? throw new ArgumentNullException(nameof(setEvent));
		this.reset = reset;
		this.setItems = setItems;
		this.goToHandler = goToHandler;
		this.loadSuggestions = loadSuggestions;
		this.refused = refused;
	}

	internal DesignerElementNode Node => node;
	internal void Set(DesignerPropertyInfo info, string value)
	{
		var before = (info.Value, info.IsNull, info.ShouldSerialize);
		Submit(set(info.Name, value), () => (info.Value, info.IsNull, info.ShouldSerialize) = (value, false, true),
			() => (info.Value, info.IsNull, info.ShouldSerialize) = before);
	}
	internal void Reset(DesignerPropertyInfo info)
	{
		var before = info.ShouldSerialize;
		Submit(reset!(info.Name), () => info.ShouldSerialize = false, () => info.ShouldSerialize = before);
	}

	/// <summary>The grid's callbacks are synchronous and read the value again at once, before the host has answered. So the row
	/// shows the new value from now on, and the old one again when the host refuses it.</summary>
	async void Submit(Task<bool> edit, Action show, Action takeBack)
	{
		// The view reports why an edit failed; its task does not.
		if (!edit.IsCompleted || await edit) show();
		if (await edit) return;
		takeBack();
		refused?.Invoke();
	}
	internal bool CanReset => reset != null;
	internal Task<IReadOnlyList<string>> LoadSuggestionsAsync(string name)
		=> loadSuggestions?.Invoke(name) ?? Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

	/// <summary>The element's class, read-only; a host that lists "$id" makes the identity editable as "Id".</summary>
	[Category("Identity"), ReadOnly(true)] public string Class => node.Type;

	/// <summary>The shared list editor's commit for an <c>ItemsCollection</c> row (design/set-items).</summary>
	void IItemsCollectionEditorHost.SetItems(string propertyName, IReadOnlyList<DesignerCollectionItemEdit> items)
	{
		if (setItems == null || !node.Properties.Any(p => p.EditorKind == "ItemsCollection" && p.Name == propertyName))
			throw new InvalidOperationException("This element has no editable items.");
		Submit(setItems(propertyName, items), () => { }, () => { });
	}

	public PropertyDescriptorCollection GetProperties()
	{
		if (properties != null) return properties;
		var list = TypeDescriptor.GetProperties(this, true).Cast<PropertyDescriptor>().ToList();
		var names = new HashSet<string>(list.Select(p => p.Name), StringComparer.Ordinal);
		foreach (var info in node.Properties)
			if (names.Add(ContributedDesignerPropertyDescriptor.DescriptorName(info.Name)))
				list.Add(new ContributedDesignerPropertyDescriptor(this, info));
		return properties = new PropertyDescriptorCollection(list.ToArray(), true);
	}

	public PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();

	DesignerEventInfo? EventNamed(string eventName)
		=> node.Events.FirstOrDefault(e => string.Equals(e.Name, eventName, StringComparison.Ordinal))
			?? node.Events.FirstOrDefault(e => string.Equals(e.Name, eventName, StringComparison.OrdinalIgnoreCase));

	string IPropertyGridEventSource.GetEventHandler(string eventName) => EventNamed(eventName)?.Handler ?? "";

	void IPropertyGridEventSource.SetEventHandler(string eventName, string handlerName)
	{
		var item = EventNamed(eventName);
		if (item == null || item.Handler == handlerName) return;
		var before = item.Handler;
		// A provider that binds events outside the document re-reads them while the view rebuilds (clearing one can
		// reveal another subscriber); only write back when that did not touch the row.
		Submit(setEvent(item.Name, handlerName), () => { if (item.Handler == before) item.Handler = handlerName; }, () => item.Handler = before);
	}

	/// <summary>A double-click on an event: binds a default handler (element_event) when none is bound.</summary>
	void IEventBindingHost.BindEvent(string eventName)
	{
		if (EventNamed(eventName) is not { } item) return;
		// An event that already has a handler goes to it (the code-behind provider opens it, creating it when missing).
		if (!string.IsNullOrEmpty(item.Handler)) { goToHandler?.Invoke(item.Handler); return; }
		((IPropertyGridEventSource)this).SetEventHandler(item.Name, (node.Name ?? node.Id).TrimStart('$') + "_" + item.Name.Replace('-', '_'));
	}

	/// <summary>A double click on the element: as on the row of its default event. Without one nothing happens.</summary>
	public void BindDefaultEvent()
	{
		if (node.Events.FirstOrDefault(e => e.IsDefault) is { } item) ((IEventBindingHost)this).BindEvent(item.Name);
	}

	public EventDescriptorCollection GetEvents() => new(node.Events.Select(e => (EventDescriptor)new RemoteEventDescriptor(e)).ToArray(), true);
	public EventDescriptorCollection GetEvents(Attribute[]? attributes) => GetEvents();
	public AttributeCollection GetAttributes() => AttributeCollection.Empty;
	public string GetClassName() => node.Type;
	public string GetComponentName() => NameOf(node);

	/// <summary>The element's name for the user: empty for an element without one, which its host names by its place ("$root1_2" in
	/// GTK, "#0" in MewUI).</summary>
	internal static string NameOf(DesignerElementNode node)
	{
		var name = string.IsNullOrEmpty(node.Name) ? node.Id : node.Name;
		return name.StartsWith('$') || name.StartsWith('#') ? "" : name;
	}

	public TypeConverter? GetConverter() => null;
	public EventDescriptor? GetDefaultEvent() => node.Events.FirstOrDefault(e => e.IsDefault) is { } item ? new RemoteEventDescriptor(item) : null;
	public PropertyDescriptor? GetDefaultProperty() => null;
	public object? GetEditor(Type editorBaseType) => null;
	public object GetPropertyOwner(PropertyDescriptor? pd) => this;

	sealed class RemoteEventDescriptor : EventDescriptor
	{
		readonly DesignerEventInfo item;

		public RemoteEventDescriptor(DesignerEventInfo item)
			: base(item.Name, new Attribute[] { new CategoryAttribute(string.IsNullOrEmpty(item.Category) ? "Events" : item.Category) }) => this.item = item;

		public override Type ComponentType => typeof(ContributedDesignerPropertyAdapter);
		public override Type EventType => typeof(EventHandler);
		public override bool IsMulticast => false;
		public override void AddEventHandler(object component, Delegate value) { }
		public override void RemoveEventHandler(object component, Delegate value) { }
		public override string Description => item.Handler;
	}
}

/// <summary>
/// One host-described property. The value travels as text the host has type-checked and canonicalised; the descriptor
/// gives the grid a native editor by <see cref="DesignerPropertyInfo.Kind"/>: a check box for Boolean, a numeric editor
/// for Number (integer or floating point by <see cref="DesignerPropertyInfo.TypeName"/>), a color picker for Color (CSS
/// color text on the wire), a drop-down for Enum, a text box with a drop-down for a text with suggestions, the shared list
/// editor for an ItemsCollection row.
/// </summary>
sealed class ContributedDesignerPropertyDescriptor : PropertyDescriptor, IItemsCollectionProperty, IItemsCollectionPropertyName, ISuggestedValuesProperty
{
	readonly ContributedDesignerPropertyAdapter owner;
	readonly DesignerPropertyInfo info;
	readonly Type type;

	public ContributedDesignerPropertyDescriptor(ContributedDesignerPropertyAdapter owner, DesignerPropertyInfo info)
		: base(DescriptorName(info.Name), CreateAttributes(info))
	{
		this.owner = owner;
		this.info = info;
		type = info.Kind switch {
			"Boolean" => typeof(bool),
			// So is a color without a value: transparent would be a color of its own.
			"Color" => typeof(System.Windows.Media.Color?),
			// A number without a value (an automatic width) is an empty field, not a zero.
			"Number" => NumberType(info.TypeName) is var number && number == typeof(double) ? typeof(double?) : number,
			_ => typeof(string)
		};
	}

	/// <summary>
	/// The name the grid binds with. The grid binds each row with new Binding(descriptor.Name), so a protocol name that
	/// is not an identifier is made one: "placeholder-text" is "PlaceholderText" (the .NET spelling, which automation
	/// addresses), a container's "layout:column-span" is "LayoutColumnSpan", "Grid.Row" is "Grid_Row", "$id" is "Id".
	/// </summary>
	internal static string DescriptorName(string name)
	{
		if (name == "$id") return "Id";
		var colon = name.IndexOf(':');
		var prefix = colon > 0 ? Pascal(name.Substring(0, colon)) : "";
		var rest = colon > 0 ? name.Substring(colon + 1) : name;
		if (colon <= 0 && rest.IndexOfAny(new[] { '-', '_' }) < 0) return rest.Replace('.', '_');
		return prefix + Pascal(rest).Replace('.', '_');
	}

	static string Pascal(string text) => string.Concat(text.Split('-', '_').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));

	/// <summary>"placeholder-text" reads "Placeholder text"; "layout:column-span" reads "Column span" (its category
	/// names the container). A host's own display name wins.</summary>
	internal static string DisplayNameOf(DesignerPropertyInfo info)
	{
		if (!string.IsNullOrEmpty(info.DisplayName) && info.DisplayName != info.Name) return info.DisplayName;
		var name = info.Name.Substring(info.Name.IndexOf(':') + 1);
		var words = name.Replace('_', '-').Split('-').Where(p => p.Length > 0).ToArray();
		return words.Length == 0 ? info.Name : char.ToUpperInvariant(words[0][0]) + words[0].Substring(1) + (words.Length > 1 ? " " + string.Join(" ", words.Skip(1)) : "");
	}

	/// <summary>Integer or floating point by the host's type name (GIR's gint/guint/gdouble, .NET's Int32/Double, ...);
	/// an unknown name is floating point.</summary>
	static Type NumberType(string typeName)
	{
		var t = (typeName ?? "").ToLowerInvariant();
		var bare = t.StartsWith("system.", StringComparison.Ordinal) ? t.Substring(7) : t;
		if (bare is "gfloat" or "gdouble" or "float" or "double" or "single" or "decimal") return typeof(double);
		if (bare.StartsWith("gu", StringComparison.Ordinal) || bare is "uint" or "ulong" or "ushort" or "byte" or "uint16" or "uint32" or "uint64") return typeof(ulong);
		if (bare is "gint" or "glong" or "gint8" or "gint16" or "gint32" or "gint64" or "gchar" or "int" or "long" or "short" or "sbyte" or "int16" or "int32" or "int64") return typeof(long);
		return typeof(double);
	}

	static Attribute[] CreateAttributes(DesignerPropertyInfo info)
	{
		var attributes = new List<Attribute> {
			new CategoryAttribute(string.IsNullOrEmpty(info.Category) ? "Misc" : info.Category),
			new DisplayNameAttribute(DisplayNameOf(info)),
			// The protocol name stays visible when it differs: it is what the source file and the framework docs use.
			new DescriptionAttribute(DescriptorName(info.Name) == info.Name ? info.Description ?? ""
				: string.IsNullOrEmpty(info.Description) ? info.Name : info.Name + " - " + info.Description),
			new ReadOnlyAttribute(DesignerPropertySemantics.IsReadOnly(info)),
		};
		if ((info.Kind == "Enum" || info.IsEnum) && info.AllowedValues.Count > 0)
			attributes.Add(new TypeConverterAttribute(typeof(ContributedDesignerEnumConverter)));
		else if (info.SuggestedValues.Count > 0)
			attributes.Add(new TypeConverterAttribute(typeof(ContributedDesignerSuggestionConverter)));
		if (HasSuggestions(info) && !DesignerPropertySemantics.IsReadOnly(info))
			attributes.Add(new EditorAttribute(typeof(ContributedSuggestionEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
		// Read-only to generic editing; the "..." editor commits the whole list.
		if (info.EditorKind == "ItemsCollection")
			attributes.Add(new EditorAttribute(typeof(ContributedItemsCollectionEditor), typeof(Xceed.Wpf.Toolkit.PropertyGrid.Editors.ITypeEditor)));
		return attributes.ToArray();
	}

	internal IReadOnlyList<string> AllowedValues => info.AllowedValues;
	internal IReadOnlyList<string> SuggestedValues => info.SuggestedValues;

	/// <summary>The <see cref="DesignerPropertyInfo.EditorKind"/> of a text whose suggestions the host gives on request
	/// (<c>design/list-suggestions</c>) instead of sending them with every element.</summary>
	const string SuggestionsEditorKind = "Suggestions";
	static bool HasSuggestions(DesignerPropertyInfo info)
		=> info.Kind == "String" && (info.EditorKind == SuggestionsEditorKind || info.SuggestedValues.Count > 0);
	public Task<IReadOnlyList<string>> LoadSuggestionsAsync()
		=> info.EditorKind == SuggestionsEditorKind ? owner.LoadSuggestionsAsync(info.Name) : Task.FromResult(SuggestedValues);
	/// <summary>An enum is one of its values; flags (Kind Enum, not IsEnum) combine them, so their text stays free.</summary>
	internal bool IsExclusiveChoice => info.IsEnum && info.AllowedValues.Count > 0;
	IReadOnlyList<string> IItemsCollectionProperty.CollectionItems => info.CollectionItems;
	IReadOnlyList<string> IItemsCollectionProperty.CollectionItemKinds => Array.Empty<string>();
	bool IItemsCollectionProperty.SupportsDataGridColumnKinds => false;
	string IItemsCollectionPropertyName.PropertyName => info.Name;

	public override Type ComponentType => typeof(ContributedDesignerPropertyAdapter);
	public override Type PropertyType => type;
	bool IsNullable => Nullable.GetUnderlyingType(type) != null;
	public override bool IsReadOnly => DesignerPropertySemantics.IsReadOnly(info);
	public override bool CanResetValue(object component) => owner.CanReset && info.ShouldSerialize && !IsReadOnly;

	public override void ResetValue(object component)
	{
		if (!CanResetValue(component)) return;
		owner.Reset(info);
		OnValueChanged(component, EventArgs.Empty);
	}

	public override bool ShouldSerializeValue(object component) => info.ShouldSerialize;

	public override object? GetValue(object? component)
	{
		if (info.IsNull && (type == typeof(string) || IsNullable)) return null;
		var text = DesignerText.Value(info) ?? "";
		if (type == typeof(bool)) return text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1" || text.Equals("yes", StringComparison.OrdinalIgnoreCase);
		if (type == typeof(double?)) return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0d;
		if (type == typeof(long)) return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 0L;
		if (type == typeof(ulong)) return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) ? u : 0UL;
		if (type == typeof(System.Windows.Media.Color?)) return CssColorText.Parse(text);
		return text;
	}

	public override void SetValue(object? component, object? value)
	{
		if (IsReadOnly) return;
		// An emptied number or color takes the value out of the source again.
		if (value == null && IsNullable) { ResetValue(component!); return; }
		var text = value switch {
			bool b => b ? "True" : "False",
			System.Windows.Media.Color c => CssColorText.Format(c),
			double d => d.ToString("R", CultureInfo.InvariantCulture),
			IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
			_ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
		};
		// The grid re-reads right after commit, from the snapshot taken at selection time.
		owner.Set(info, text);
		OnValueChanged(component, EventArgs.Empty);
	}
}

/// <summary>CSS color text (what GTK's gdk_rgba_parse and the web take) to and from a WPF color. CSS hex order puts
/// alpha last, unlike WPF's #AARRGGBB.</summary>
static class CssColorText
{
	public static System.Windows.Media.Color? Parse(string text)
	{
		var t = text.Trim();
		if (t.StartsWith("#", StringComparison.Ordinal)) {
			var hex = t.Substring(1);
			if (!hex.All(Uri.IsHexDigit)) return null;
			int Digit(int i, int width) { var v = Convert.ToInt32(hex.Substring(i * width, width), 16); return width == 1 ? v * 17 : v; }
			switch (hex.Length) {
				case 3: return System.Windows.Media.Color.FromArgb(255, (byte)Digit(0, 1), (byte)Digit(1, 1), (byte)Digit(2, 1));
				case 4: return System.Windows.Media.Color.FromArgb((byte)Digit(3, 1), (byte)Digit(0, 1), (byte)Digit(1, 1), (byte)Digit(2, 1));
				case 6: return System.Windows.Media.Color.FromArgb(255, (byte)Digit(0, 2), (byte)Digit(1, 2), (byte)Digit(2, 2));
				case 8: return System.Windows.Media.Color.FromArgb((byte)Digit(3, 2), (byte)Digit(0, 2), (byte)Digit(1, 2), (byte)Digit(2, 2));
				default: return null;
			}
		}
		if (t.StartsWith("rgb", StringComparison.OrdinalIgnoreCase) && t.IndexOf('(') is var open and > 0 && t.EndsWith(")", StringComparison.Ordinal)) {
			var parts = t.Substring(open + 1, t.Length - open - 2).Split(',').Select(p => p.Trim()).ToArray();
			if (parts.Length is not (3 or 4)) return null;
			static byte Channel(string p) => p.EndsWith("%", StringComparison.Ordinal)
				? (byte)Math.Round(Math.Clamp(double.Parse(p.TrimEnd('%'), CultureInfo.InvariantCulture), 0, 100) * 2.55)
				: (byte)Math.Clamp(double.Parse(p, CultureInfo.InvariantCulture), 0, 255);
			try {
				var alpha = parts.Length == 4 ? (byte)Math.Round(Math.Clamp(double.Parse(parts[3], CultureInfo.InvariantCulture), 0, 1) * 255) : (byte)255;
				return System.Windows.Media.Color.FromArgb(alpha, Channel(parts[0]), Channel(parts[1]), Channel(parts[2]));
			} catch (FormatException) { return null; }
		}
		// CSS color names: WPF's named colors are the same X11/CSS set.
		var named = typeof(System.Windows.Media.Colors).GetProperty(t, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.IgnoreCase);
		return named?.GetValue(null) is System.Windows.Media.Color c ? c : null;
	}

	public static string Format(System.Windows.Media.Color c) => c.A == 255
		? $"#{c.R:x2}{c.G:x2}{c.B:x2}"
		: string.Create(CultureInfo.InvariantCulture, $"rgba({c.R},{c.G},{c.B},{Math.Round(c.A / 255.0, 3)})");
}

/// <summary>A closed list of values (an enum).</summary>
sealed class ContributedDesignerEnumConverter : StringConverter
{
	public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => context?.PropertyDescriptor is ContributedDesignerPropertyDescriptor;
	public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => context?.PropertyDescriptor is ContributedDesignerPropertyDescriptor { IsExclusiveChoice: true };
	public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context)
		=> new((context?.PropertyDescriptor as ContributedDesignerPropertyDescriptor)?.AllowedValues.ToArray() ?? Array.Empty<string>());
}

/// <summary>Suggested values that still allow free text.</summary>
sealed class ContributedDesignerSuggestionConverter : StringConverter
{
	public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => context?.PropertyDescriptor is ContributedDesignerPropertyDescriptor;
	public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => false;
	public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context)
		=> new((context?.PropertyDescriptor as ContributedDesignerPropertyDescriptor)?.SuggestedValues.ToArray() ?? Array.Empty<string>());
}
