// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The editor option registry. Behaviour follows the MIT-licensed reference implementation in
// microsoft/vs-editor-api (src/Editor/Text/Impl/EditorOptions/EditorOptionsFactoryService.cs), without MEF:
// definitions are collected by reflection over the contract assemblies, or registered explicitly, and the
// global options carry each definition's default value.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace LeXtudio.OpenDevelop.VSEditor;

public sealed class AvalonEditorOptionsFactoryService : IEditorOptionsFactoryService
{
	static readonly Lazy<AvalonEditorOptionsFactoryService> defaultInstance = new(
		() => new AvalonEditorOptionsFactoryService(DiscoverDefinitions(typeof(EditorOptionDefinition).Assembly, typeof(DefaultTextViewOptions).Assembly)),
		System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

	readonly Dictionary<string, EditorOptionDefinition> definitions = new(StringComparer.Ordinal);
	readonly object gate = new();
	AvalonEditorOptions globalOptions;

	/// <summary>The shared registry holding every option definition of the VS editor contract assemblies.</summary>
	public static AvalonEditorOptionsFactoryService Default => defaultInstance.Value;

	public AvalonEditorOptionsFactoryService(IEnumerable<EditorOptionDefinition> definitions)
	{
		if (definitions == null)
			throw new ArgumentNullException(nameof(definitions));
		foreach (var definition in definitions)
			Register(definition);
	}

	/// <summary>
	/// Instantiates the concrete option definitions of the given assemblies. A definition is recognised the way the
	/// editor's MEF catalog does: a concrete <see cref="EditorOptionDefinition"/> with a <see cref="NameAttribute"/>.
	/// </summary>
	public static IReadOnlyList<EditorOptionDefinition> DiscoverDefinitions(params Assembly[] assemblies)
	{
		var found = new List<EditorOptionDefinition>();
		foreach (var type in assemblies.SelectMany(a => a.GetTypes()))
		{
			if (type.IsAbstract || !typeof(EditorOptionDefinition).IsAssignableFrom(type) || type.GetCustomAttribute<NameAttribute>() == null)
				continue;
			found.Add((EditorOptionDefinition)Activator.CreateInstance(type, nonPublic: true));
		}
		return found;
	}

	/// <summary>Adds a definition. A second definition with the same name is an error, as it is in the editor.</summary>
	public void Register(EditorOptionDefinition definition)
	{
		if (definition == null)
			throw new ArgumentNullException(nameof(definition));
		lock (gate)
		{
			if (globalOptions != null)
				throw new InvalidOperationException("Definitions must be registered before the global options are first used.");
			if (!definitions.TryAdd(definition.Name, definition))
				throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Duplicate EditorOptionDefinition named {0}", definition.Name));
		}
	}

	public IEditorOptions GlobalOptions
	{
		get
		{
			lock (gate)
				return globalOptions ??= new AvalonEditorOptions(this, parent: null, scope: null);
		}
	}

	public IEditorOptions GetOptions(IPropertyOwner scope)
	{
		if (scope == null)
			throw new ArgumentNullException(nameof(scope));
		return scope.Properties.GetOrCreateSingletonProperty<IEditorOptions>(
			() => new AvalonEditorOptions(this, (AvalonEditorOptions)GlobalOptions, scope));
	}

	public IEditorOptions CreateOptions() => new AvalonEditorOptions(this, (AvalonEditorOptions)GlobalOptions, scope: null);

	/// <summary>The definition with this name, or null.</summary>
	public EditorOptionDefinition GetOptionDefinition(string optionId)
	{
		if (optionId == null)
			return null;
		lock (gate)
			return definitions.TryGetValue(optionId, out var definition) ? definition : null;
	}

	internal EditorOptionDefinition GetOptionDefinitionOrThrow(string optionId)
	{
		return GetOptionDefinition(optionId) ?? throw new ArgumentException(
			string.Format(CultureInfo.CurrentCulture, "No EditorOptionDefinition export found for the given option name: {0}", optionId),
			nameof(optionId));
	}

	internal IEnumerable<EditorOptionDefinition> GetSupportedOptions(IPropertyOwner scope)
	{
		EditorOptionDefinition[] snapshot;
		lock (gate)
			snapshot = definitions.Values.ToArray();
		return snapshot.Where(d => scope == null || d.IsApplicableToScope(scope));
	}
}
