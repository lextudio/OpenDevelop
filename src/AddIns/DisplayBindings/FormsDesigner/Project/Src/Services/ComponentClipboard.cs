#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>What a copy keeps of one component: enough to add it again to any form.</summary>
	sealed record CopiedComponent(string Name, string Type, string Parent, int X, int Y, int Width, int Height, bool IsControl,
		IReadOnlyList<CopiedProperty> Properties)
	{
		/// <summary>The properties that read a setting of the project, each with the setting's name.</summary>
		public IReadOnlyList<CopiedProperty>? Settings { get; init; }

		/// <summary>What the component has from the form's .resx file or from the project's resources.</summary>
		public IReadOnlyList<CopiedResource>? Resources { get; init; }

		/// <summary>What only its code says: the items of its collections, the components it refers to, and values that are not edited as text.</summary>
		public CopiedCode? Code { get; init; }
	}

	/// <param name="More">For a binding: what its code says after the source and the member, such as an update mode or a format.</param>
	sealed record CopiedProperty(string Name, string Value, string? More = null);

	/// <summary>Copied components and everything in them, each after its container, siblings in the order of their container. They travel
	/// as text in a clipboard format of their own, so that another form and another OpenDevelop can take them.</summary>
	sealed record CopiedComponents(IReadOnlyList<CopiedComponent> Items)
	{
		/// <summary>The name changes when an older version could not read the text any more.</summary>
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
					Add(component, false);
			return new CopiedComponents(items);

			bool HasSelectedAncestor(DesignerComponentInfo component)
			{
				while (byName.TryGetValue(component.Parent, out var parent)) {
					if (selected.Contains(parent.Name)) return true;
					component = parent;
				}
				return false;
			}

			void Add(DesignerComponentInfo component, bool withContainer)
			{
				items.Add(new CopiedComponent(component.Name, component.Type, component.Parent, component.X, component.Y, component.Width, component.Height,
					component.IsControl, component.Properties.Where(property => CanCopy(property) || withContainer && IsCell(component, property)).Select(property => new CopiedProperty(property.Name, property.Value)).ToList()));
				// A component without a name could be anybody's parent.
				if (component.Name.Length > 0)
					foreach (var child in children[component.Name]) Add(child, true);
			}
		}

		/// <summary>The language that the bindings' further arguments are written in.</summary>
		public bool VisualBasic { get; init; }

		/// <summary>Begins the names of the design host's rows for bindings, whose value is "source - member".</summary>
		const string BindingRow = "DataBindings_";
		const string BindingSeparator = " - ";

		/// <summary>Adds what only the designer file tells: the settings that properties read, and the further arguments of bindings.</summary>
		public CopiedComponents WithBindings(string source, bool visualBasic, IReadOnlyDictionary<(string Component, string Property), string> settings)
			=> new(Items.Select(item => {
				var bound = settings.Where(setting => setting.Key.Component == item.Name).Select(setting => new CopiedProperty(setting.Key.Property, setting.Value)).ToList();
				return item with {
					Settings = bound,
					Properties = item.Properties.Where(property => !bound.Any(setting => property.Name == BindingRow + setting.Name))
						.Select(property => property.Name.StartsWith(BindingRow, StringComparison.Ordinal)
							? property with { More = SettingsBindingSource.FurtherArguments(source, visualBasic, item.Name, property.Name[BindingRow.Length..]) } : property).ToList()
				};
			}).ToList()) { VisualBasic = visualBasic };

		/// <summary>Adds the images and other values that the components have in .resx files.</summary>
		public CopiedComponents WithResources(DesignerSessionState state, string source, IReadOnlyList<byte[]> resources, Func<string, bool> isProjectResource)
			=> this with { Items = Items.Select(item => {
				var properties = state.Components.First(component => component.Name == item.Name).Properties;
				return item with { Resources = CopiedResources.Read(source, VisualBasic, item.Name, resources,
					name => properties.FirstOrDefault(property => property.Name == name)?.TypeName, isProjectResource) };
			}).ToList() };

		/// <summary>The designer file that the components come from: only there a name means the same component.</summary>
		public string? Source { get; init; }

		/// <summary>Adds what only the designer file tells of the components, after the values that are copied otherwise.</summary>
		/// <param name="form">The name of the form's class.</param>
		public CopiedComponents WithCode(DesignerSessionState state, string source, string form, string fileName, IReadOnlyList<byte[]> resources)
		{
			var components = state.Components.ToDictionary(component => component.Name, StringComparer.Ordinal);
			var copied = Items.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
			return this with { Source = fileName, Items = Items.Select(item => item with { Code = CopiedCode.Read(source, VisualBasic, item.Name, form, components.Keys,
				// A column is neither in the tray nor in a container.
				name => components.TryGetValue(name, out var part) && part is { IsControl: false, IsTrayComponent: false, Parent: "" },
				name => item.Properties.Any(property => property.Name == name) || item.Settings?.Any(setting => setting.Name == name) == true || item.Resources?.Any(resource => resource.Property == name) == true,
				copied.Contains, key => CopiedResources.EntryOf(resources, key) is { MimeType: null or "" } entry ? entry.Value : null,
				name => CopiedResources.LocalizedValues(source, VisualBasic, name, resources)) }).ToList() };
		}

		/// <summary>Whether something is written into the code when all components are there.</summary>
		public bool HasCode => Items.Any(item => item.Resources?.Count > 0 || item.Code is { Statements.Count: > 0 } or { Unknown.Count: > 0 });

		/// <summary>Writes what <see cref="WithCode"/> took for the components that have a new name.</summary>
		/// <param name="existing">The names of the components of the form that takes them.</param>
		public string WriteCode(string source, bool visualBasic, string fileName, Func<string, string?> newName, IReadOnlyCollection<string> existing, ISet<string> used, ICollection<string> left)
		{
			var isSameForm = string.Equals(Source, fileName, StringComparison.OrdinalIgnoreCase);
			foreach (var item in Items)
				if (item.Code is { } code && newName(item.Name) is { } name)
					source = code.Write(source, visualBasic, name, other => newName(other) ?? (isSameForm && existing.Contains(other) ? other : null), used, left);
			return source;
		}

		/// <summary>Whether the copy needs a .resx file on the form that takes it.</summary>
		public bool HasResources => Items.Any(item => item.Resources?.Any(resource => resource.Entry != null) == true);

		/// <summary>Writes those values into the designer file and the .resx for the components that have a new name.
		/// <paramref name="left"/> gets what this form cannot take.</summary>
		public string WriteResources(string source, bool visualBasic, Func<string, string?> newName, ref byte[] resx, Func<string, bool> isProjectResource, ICollection<string> left)
		{
			foreach (var item in Items)
				if (item.Resources?.Count > 0 && newName(item.Name) is { } name)
					source = CopiedResources.Write(source, visualBasic, name, item.Resources, ref resx, isProjectResource, left);
			return source;
		}

		/// <summary>Whether a property names other components or their members, so that it is set when all components are there: first the
		/// sources, then the members, then the bindings. Null for any other property.</summary>
		public static int? DataOrder(string property) => property switch {
			"DataSource" => 0,
			"DataMember" or "DisplayMember" or "ValueMember" => 1,
			_ => property.StartsWith(BindingRow, StringComparison.Ordinal) ? 2 : null
		};

		/// <summary>The value of a property that names a component, with the name that the component has on this form.</summary>
		public static string Renamed(CopiedProperty property, Func<string, string> newName)
		{
			var end = property.Name.StartsWith(BindingRow, StringComparison.Ordinal) ? property.Value.IndexOf(BindingSeparator, StringComparison.Ordinal) : -1;
			return end >= 0 ? newName(property.Value[..end]) + property.Value[end..] : property.Name == "DataSource" ? newName(property.Value) : property.Value;
		}

		/// <summary>Writes into the designer file what <see cref="WithBindings"/> took, for the components that have a new name.</summary>
		public string WriteBindings(string source, bool visualBasic, Func<string, string?> newName, Func<string, CopiedProperty, ProjectSetting?> findSetting)
		{
			foreach (var item in Items) {
				if (newName(item.Name) is not { } name) continue;
				foreach (var property in item.Properties)
					if (VisualBasic == visualBasic && !string.IsNullOrEmpty(property.More))
						source = SettingsBindingSource.SetFurtherArguments(source, visualBasic, name, property.Name[BindingRow.Length..], property.More);
				foreach (var setting in item.Settings ?? [])
					if (findSetting(name, setting) is { } found)
						source = SettingsBindingSource.Set(source, visualBasic, name, setting.Name, found, bindable: item.IsControl);
			}
			return source;
		}

		public string ToText() => JsonSerializer.Serialize(this);

		/// <summary>Null for a text that is not one of ours.</summary>
		public static CopiedComponents? Parse(string? text)
		{
			if (string.IsNullOrEmpty(text)) return null;
			try {
				return JsonSerializer.Deserialize<CopiedComponents>(text) is { Items: { Count: > 0 } items } copied
					&& items.All(item => item is { Name: not null, Type.Length: > 0, Parent: not null, Properties: not null } && !item.Type.EndsWith('.') && item.Properties.All(property => property is { Name: not null }
						&& (property.More == null || property.Name.StartsWith(BindingRow, StringComparison.Ordinal))) && item.Settings?.Any(setting => setting?.Name == null) != true
						&& item.Resources?.Any(resource => resource?.IsValid != true) != true && item.Code?.IsValid != false) ? copied : null;
			} catch (JsonException) {
				return null;
			}
		}

		/// <summary>The name of each copied component on the form that takes it: its own when that is free there, so that code written for it
		/// still fits, else a new one by its type as the Toolbox does it.</summary>
		public IReadOnlyDictionary<string, string> NewNames(IEnumerable<string> taken)
		{
			// Names that differ only in case are the same in Visual Basic; its set of names says so.
			var used = new HashSet<string>(taken, (taken as HashSet<string>)?.Comparer ?? StringComparer.Ordinal);
			var names = new Dictionary<string, string>(StringComparer.Ordinal);
			// Before any new name is made, which could be that of a component further on.
			foreach (var item in Items)
				if (IsName(item.Name) && used.Add(item.Name)) names[item.Name] = item.Name;
			foreach (var item in Items) {
				if (names.ContainsKey(item.Name)) continue;
				// The panel of a SplitContainer keeps its name in the container, which came before it.
				var dot = item.Name.LastIndexOf('.');
				if (dot > 0 && names.TryGetValue(item.Name[..dot], out var owner)) {
					names[item.Name] = owner + item.Name[dot..];
					continue;
				}
				var shortType = item.Type[(item.Type.LastIndexOf('.') + 1)..];
				var prefix = char.ToLowerInvariant(shortType[0]) + shortType[1..];
				var suffix = 1;
				while (!used.Add(prefix + suffix)) suffix++;
				names[item.Name] = prefix + suffix;
			}
			return names;

			// The text on the clipboard can come from anywhere, and the form may be of the other language.
			static bool IsName(string name) => SyntaxFacts.IsValidIdentifier(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None
				&& Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.IsValidIdentifier(name)
				&& Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.GetKeywordKind(name) == Microsoft.CodeAnalysis.VisualBasic.SyntaxKind.None;
		}

		/// <summary>The place in a TableLayoutPanel, which is an argument of Controls.Add and so never a property to serialize.</summary>
		static bool IsCell(DesignerComponentInfo component, DesignerPropertyInfo property)
			=> property is { Name: "Column" or "Row", TypeName: "System.Int32" } && component.Properties.Any(other => other.TypeName == "System.Windows.Forms.TableLayoutPanelCellPosition");

		static bool CanCopy(DesignerPropertyInfo property)
		{
			// Copy/paste is another generic scalar-edit path. Keep its eligibility on the same protocol boundary as the Properties
			// pad, so that an opaque/read-only value from a host that omitted IsReadOnly cannot be copied and later submitted as text.
			if (!property.ShouldSerialize || DesignerPropertySemantics.IsReadOnly(property) || property.IsNull
				|| property.Name is "Name" or "Location" or "Size" or "Bounds" or "Parent"
				// CopiedCode takes the styles of cells, with the variables that they are made in.
				|| property.Name.Contains("CellStyle.", StringComparison.Ordinal)) return false;
			return property.IsEnum || property.Name == "DataSource" || property.TypeName is "System.String" or "System.Boolean" or "System.Char"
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
