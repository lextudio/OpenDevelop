using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>The Url of a WebBrowser as the code says it. LibreWinForms returns the address of the page that is shown, of which there is none
/// in the designer. The designer of Microsoft's WebBrowser keeps the address in the same way.</summary>
sealed class SourceUrl(PropertyDescriptor url) : PropertyDescriptor(url)
{
	static readonly ConditionalWeakTable<object, Uri> urls = new();

	/// <summary>The property to use in place of a property of an object: itself, except for that Url.</summary>
	public static PropertyDescriptor Of(PropertyDescriptor property, object? component)
#if MICROSOFT_WINFORMS
		=> property;
#else
		=> component is System.Windows.Forms.WebBrowser && property.Name == nameof(System.Windows.Forms.WebBrowser.Url) ? new SourceUrl(property) : property;
#endif

	public override Type ComponentType => url.ComponentType;
	public override Type PropertyType => url.PropertyType;
	public override TypeConverter Converter => url.Converter;
	public override bool IsReadOnly => false;

	public override object? GetValue(object? component) => component != null && urls.TryGetValue(component, out var value) ? value : null;

	public override void SetValue(object? component, object? value)
	{
		if (component == null) return;
		if (value is Uri { OriginalString.Length: > 0 } address) urls.AddOrUpdate(component, address);
		else urls.Remove(component);
	}

	public override bool CanResetValue(object component) => ShouldSerializeValue(component);
	public override void ResetValue(object component) => SetValue(component, null);
	public override bool ShouldSerializeValue(object component) => GetValue(component) != null;
}
