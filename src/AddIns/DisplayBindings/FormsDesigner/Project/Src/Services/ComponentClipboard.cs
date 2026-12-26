#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>What a copy keeps of one component: enough to add it again to any form.</summary>
	sealed record CopiedComponent(string Name, string Type, string Parent, int X, int Y, int Width, int Height, bool IsControl,
		IReadOnlyList<CopiedProperty> Properties);

	sealed record CopiedProperty(string Name, string Value);

	/// <summary>Copied components and everything in them, each after its container, siblings in the order of their container. They travel
	/// as text in a clipboard format of their own, so that another form and another OpenDevelop can take them.</summary>
	sealed record CopiedComponents(IReadOnlyList<CopiedComponent> Items)
	{
		/// <summary>The name changes with the content of the text.</summary>
		public const string Format = "OpenDevelop.WindowsForms.Components.1";

		public static CopiedComponents Take(DesignerSessionState state, IEnumerable<string> names)
		{
			// The order of Controls decides what lies on top and how docked controls share the room.
			var order = new Dictionary<string, int>(StringComparer.Ordinal);
			if (state.Tree != null)
				foreach (var node in DesignerStandardCommands.Flatten(state.Tree))
					order.TryAdd(node.Id, order.Count);
			var sorted = state.Components.OrderBy(component => order.TryGetValue(component.Name, out var index) ? index : int.MaxValue).ToList();
			var byName = sorted.GroupBy(component => component.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
			var children = sorted.ToLookup(component => component.Parent, StringComparer.Ordinal);
			var selected = new HashSet<string>(names, StringComparer.Ordinal);
			var items = new List<CopiedComponent>();
			foreach (var component in sorted)
				if (selected.Contains(component.Name) && !HasSelectedAncestor(component))
					Add(component);
			return new CopiedComponents(items);

			bool HasSelectedAncestor(DesignerComponentInfo component)
			{
				while (byName.TryGetValue(component.Parent, out var parent)) {
					if (selected.Contains(parent.Name)) return true;
					component = parent;
				}
				return false;
			}

			void Add(DesignerComponentInfo component)
			{
				items.Add(new CopiedComponent(component.Name, component.Type, component.Parent, component.X, component.Y, component.Width, component.Height,
					component.IsControl, component.Properties.Where(CanCopy).Select(property => new CopiedProperty(property.Name, property.Value)).ToList()));
				// A component without a name could be anybody's parent.
				if (component.Name.Length > 0)
					foreach (var child in children[component.Name]) Add(child);
			}
		}

		public string ToText() => JsonSerializer.Serialize(this);

		/// <summary>Null for a text that is not one of ours.</summary>
		public static CopiedComponents? Parse(string? text)
		{
			if (string.IsNullOrEmpty(text)) return null;
			try {
				return JsonSerializer.Deserialize<CopiedComponents>(text) is { Items: { Count: > 0 } items } copied
					&& items.All(item => item is { Name: not null, Type.Length: > 0, Parent: not null, Properties: not null } && !item.Type.EndsWith('.') && item.Properties.All(property => property is { Name: not null })) ? copied : null;
			} catch (JsonException) {
				return null;
			}
		}

		/// <summary>A new name for each copied component, by its type as the Toolbox does it.</summary>
		public IReadOnlyDictionary<string, string> NewNames(IEnumerable<string> taken)
		{
			var used = new HashSet<string>(taken, StringComparer.Ordinal);
			var names = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var item in Items) {
				var shortType = item.Type[(item.Type.LastIndexOf('.') + 1)..];
				var prefix = char.ToLowerInvariant(shortType[0]) + shortType[1..];
				var suffix = 1;
				while (!used.Add(prefix + suffix)) suffix++;
				names[item.Name] = prefix + suffix;
			}
			return names;
		}

		static bool CanCopy(DesignerPropertyInfo property)
		{
			// Copy/paste is another generic scalar-edit path. Keep its eligibility on the same protocol boundary as the Properties
			// pad, so that an opaque/read-only value from a host that omitted IsReadOnly cannot be copied and later submitted as text.
			if (!property.ShouldSerialize || DesignerPropertySemantics.IsReadOnly(property) || property.IsNull
				|| property.Name is "Name" or "Location" or "Size" or "Bounds" or "Parent") return false;
			return property.IsEnum || property.TypeName is "System.String" or "System.Boolean" or "System.Char"
				or "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16"
				or "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64"
				or "System.Single" or "System.Double" or "System.Decimal"
				or "System.Drawing.Point" or "System.Drawing.Size" or "System.Drawing.Color"
				or "System.Drawing.Font" or "System.Windows.Forms.Padding";
		}
	}

	/// <summary>The system clipboard as the Windows Forms designer uses it. Whatever is copied later, here or in another program, takes the
	/// place of the components.</summary>
	static class ComponentClipboard
	{
		// The last copy when the system clipboard could not take it, with what was there then: it counts until something else is there.
		static (string Text, string? Instead)? notOnTheSystemClipboard;

		public static void Set(CopiedComponents components)
		{
			var text = components.ToText();
			try {
				System.Windows.Clipboard.SetDataObject(new System.Windows.DataObject(CopiedComponents.Format, text), true);
				notOnTheSystemClipboard = null;
			} catch (Exception) {
				notOnTheSystemClipboard = (text, SystemContent());
			}
		}

		static string? Fallback {
			get {
				if (notOnTheSystemClipboard is { } copy && SystemContent() is { } content) {
					// What kept the copy out often kept the content from being read, too, so the first that can be read counts as the one of then.
					if (copy.Instead == null) notOnTheSystemClipboard = (copy.Text, content);
					else if (copy.Instead != content) notOnTheSystemClipboard = null;
				}
				return notOnTheSystemClipboard?.Text;
			}
		}

		/// <summary>Tells one content of the system clipboard from another, by its formats and its text; null while it cannot be read.</summary>
		static string? SystemContent()
		{
			try {
				return string.Join("|", System.Windows.Clipboard.GetDataObject()?.GetFormats() ?? Array.Empty<string>()) + "\n" + System.Windows.Clipboard.GetText();
			} catch (Exception) {
				return null;
			}
		}

		/// <summary>Asked for each time a menu or a command updates, so it does not read the components.</summary>
		public static bool HasComponents {
			get {
				if (Fallback != null) return true;
				try {
					return System.Windows.Clipboard.ContainsData(CopiedComponents.Format);
				} catch (Exception) {
					return false;
				}
			}
		}

		public static CopiedComponents? Get()
		{
			if (Fallback is { } text) return CopiedComponents.Parse(text);
			try {
				return CopiedComponents.Parse(System.Windows.Clipboard.GetData(CopiedComponents.Format) as string);
			} catch (Exception) {
				return null;
			}
		}
	}
}
