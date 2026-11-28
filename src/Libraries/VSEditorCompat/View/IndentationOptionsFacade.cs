// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The indentation settings of the IDE's own option classes (ConvertTabsToSpaces, IndentationSize, UseSmartIndentation),
// expressed as reads and writes of the editor option registry. The registry is the only place the values live; this
// type is the old names for them, so an old option class can delegate here and keep its public surface.
//
//   ConvertTabsToSpaces   <->  DefaultOptions.ConvertTabsToSpacesOptionId
//   IndentationSize       <->  IndentSizeOptionId and TabSizeOptionId (one value drives both)
//   UseSmartIndentation   <->  IndentStyleId (Smart is true; Block and None are false)
//
// The old classes have one number for the width of a tab and of an indent. The registry has two; if a VS-side consumer
// makes them differ, IndentationSize reports the indent size.

using System;
using System.ComponentModel;

using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;

namespace LeXtudio.OpenDevelop.VSEditor;

public sealed class IndentationOptionsFacade : IDisposable
{
	readonly IEditorOptions registry;
	int suppressed;
	bool sizeChangedWhileSuppressed;

	public IndentationOptionsFacade(IEditorOptions registry)
	{
		this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
		registry.OptionChanged += OnRegistryOptionChanged;
	}

	/// <summary>Raised with the old property name when a mapped option changes, whoever changed it.</summary>
	public event PropertyChangedEventHandler PropertyChanged;

	public bool ConvertTabsToSpaces
	{
		get => registry.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId);
		set => registry.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, value);
	}

	public int IndentationSize
	{
		get => registry.GetOptionValue(DefaultOptions.IndentSizeOptionId);
		set
		{
			if (value < 1)
				throw new ArgumentOutOfRangeException(nameof(value), value, "The indentation size must be at least 1.");

			// Two options change, one setting did: report it once.
			suppressed++;
			try
			{
				registry.SetOptionValue(DefaultOptions.IndentSizeOptionId, value);
				registry.SetOptionValue(DefaultOptions.TabSizeOptionId, value);
			}
			finally
			{
				suppressed--;
			}

			if (suppressed == 0 && sizeChangedWhileSuppressed)
			{
				sizeChangedWhileSuppressed = false;
				Raise(nameof(IndentationSize));
			}
		}
	}

	public bool UseSmartIndentation
	{
		get => registry.GetOptionValue(DefaultOptions.IndentStyleId) == IndentingStyle.Smart;
		set
		{
			var current = registry.GetOptionValue(DefaultOptions.IndentStyleId);
			if (value)
				registry.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.Smart);
			else if (current == IndentingStyle.Smart)
				registry.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.Block);
			// Already Block or None: both read as false, and a false must not turn None into Block.
		}
	}

	/// <summary>
	/// Gives the registry the IDE's own default indentation, which differs from the editor's (the editor inserts spaces
	/// and indents smartly only on request; this IDE inserts tabs and indents smartly). Call it before stored settings are
	/// loaded, so the stored values override it.
	/// </summary>
	public static void SeedDefaults(IEditorOptions registry, bool convertTabsToSpaces, int indentationSize, bool useSmartIndentation)
	{
		using var facade = new IndentationOptionsFacade(registry)
		{
			ConvertTabsToSpaces = convertTabsToSpaces,
			IndentationSize = indentationSize,
		};
		facade.UseSmartIndentation = useSmartIndentation;
	}

	public void Dispose() => registry.OptionChanged -= OnRegistryOptionChanged;

	void OnRegistryOptionChanged(object sender, EditorOptionChangedEventArgs e)
	{
		switch (e.OptionId)
		{
			case DefaultOptions.ConvertTabsToSpacesOptionName:
				Raise(nameof(ConvertTabsToSpaces));
				break;
			case DefaultOptions.IndentSizeOptionName:
			case DefaultOptions.TabSizeOptionName:
				if (suppressed > 0)
					sizeChangedWhileSuppressed = true;
				else
					Raise(nameof(IndentationSize));
				break;
			case DefaultOptions.IndentStyleName:
				Raise(nameof(UseSmartIndentation));
				break;
		}
	}

	void Raise(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
