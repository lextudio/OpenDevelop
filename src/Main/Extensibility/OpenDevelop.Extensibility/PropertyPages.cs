using System;
using System.Collections.Generic;

namespace OpenDevelop.Extensibility.Workspaces
{
	/// <summary>
	/// A page of project properties, after VS's project query <c>IPropertyPageSnapshot</c>. It describes the properties; their
	/// values are read with <c>GetProjectConfigurationAsync</c> or <c>GetProjectPropertiesAsync</c> and changed with
	/// <c>SetProperty</c> or <c>SetConfigurationProperty</c>.
	/// </summary>
	/// <param name="Name">The rule's name, such as <c>Application</c>.</param>
	/// <param name="DisplayName">The page's title.</param>
	public sealed record PropertyPageSnapshot(string Name, string DisplayName)
	{
		public string? Description { get; init; }

		/// <summary>The position among the pages; lower comes first.</summary>
		public int Order { get; init; }

		/// <summary>The rule's <c>PageTemplate</c>, such as <c>generic</c>, <c>tool</c> or <c>debugger</c>.</summary>
		public string Kind { get; init; } = "generic";

		/// <summary>The rule file the page comes from: one of the IDE's own, or one that the project names as a <c>PropertyPageSchema</c> item.</summary>
		public string? RuleFile { get; init; }

		public IReadOnlyList<PropertyCategorySnapshot> Categories { get; init; } = Array.Empty<PropertyCategorySnapshot>();

		/// <summary>The properties in the order the rule gives them.</summary>
		public IReadOnlyList<UIPropertySnapshot> Properties { get; init; } = Array.Empty<UIPropertySnapshot>();

		/// <summary>The item type the rule reads, when its data source names one; such a rule gives <see cref="ProjectConfigurationSnapshot.RuleResults"/>.</summary>
		public string? ItemType { get; init; }
	}

	/// <summary>A group of properties on a page, after VS's project query <c>ICategorySnapshot</c>.</summary>
	public sealed record PropertyCategorySnapshot(string Name, string DisplayName)
	{
		public string? Description { get; init; }

		public int Order { get; init; }
	}

	/// <summary>The kind of value a property on a page holds.</summary>
	public enum UIPropertyType
	{
		String,
		Bool,
		Int,
		Enum,
		/// <summary>An enumeration whose values only the project system knows; <see cref="UIPropertySnapshot.SupportedValues"/> is empty.</summary>
		DynamicEnum,
		/// <summary>Values separated by semicolons.</summary>
		StringList,
	}

	/// <summary>The description of one property on a page, after VS's project query <c>IUIPropertySnapshot</c>.</summary>
	/// <param name="Name">The MSBuild property's name.</param>
	public sealed record UIPropertySnapshot(string Name, string DisplayName)
	{
		public string? Description { get; init; }

		public UIPropertyType Type { get; init; }

		/// <summary>The <see cref="PropertyCategorySnapshot.Name"/> it belongs to, or null.</summary>
		public string? Category { get; init; }

		/// <summary>The position on its page.</summary>
		public int Order { get; init; }

		public bool IsVisible { get; init; } = true;

		public bool IsReadOnly { get; init; }

		/// <summary>Whether one value applies to every configuration (the rule's data source has no configuration condition).</summary>
		public bool ConfigurationIndependent { get; init; }

		/// <summary>Where the value is written: <see cref="ProjectPropertyStorage.ProjectFile"/> or <see cref="ProjectPropertyStorage.UserFile"/>.</summary>
		public ProjectPropertyStorage Storage { get; init; } = ProjectPropertyStorage.ProjectFile;

		public string? HelpUrl { get; init; }

		/// <summary>Other words a search for the property should match, as the rule gives them; null when it gives none.</summary>
		public string? SearchTerms { get; init; }

		/// <summary>The values an <see cref="UIPropertyType.Enum"/> property allows.</summary>
		public IReadOnlyList<SupportedValueSnapshot> SupportedValues { get; init; } = Array.Empty<SupportedValueSnapshot>();

		/// <summary>The editors the rule names for the property (<c>ValueEditors</c>), such as a file or folder picker.</summary>
		public IReadOnlyList<UIPropertyEditorSnapshot> Editors { get; init; } = Array.Empty<UIPropertyEditorSnapshot>();
	}

	/// <summary>An editor for a property, after VS's project query <c>IUIPropertyEditorSnapshot</c>.</summary>
	/// <param name="Name">The rule's <c>EditorType</c>.</param>
	public sealed record UIPropertyEditorSnapshot(string Name)
	{
		/// <summary>The editor's settings (its <c>NameValuePair</c> metadata), after VS's <c>IUIEditorMetadataSnapshot</c>.</summary>
		public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
	}

	/// <summary>One value an enumeration property allows, after VS's project query <c>ISupportedValueSnapshot</c>.</summary>
	public sealed record SupportedValueSnapshot(string Value, string DisplayName);
}
