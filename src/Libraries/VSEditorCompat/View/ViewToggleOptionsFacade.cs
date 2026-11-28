// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The on/off view settings of the IDE's own option classes, expressed as reads and writes of the editor option registry.
//
//   ShowLineNumbers           <->  DefaultTextViewHostOptions.LineNumberMarginId
//   EnableChangeMarkerMargin  <->  DefaultTextViewHostOptions.ChangeTrackingId
//   CtrlClickGoToDefinition   <->  DefaultTextViewOptions.ClickGoToDefEnabledId
//   MouseWheelZoom            <->  DefaultTextViewOptions.EnableMouseWheelZoomId

using System;
using System.ComponentModel;

using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;

namespace LeXtudio.OpenDevelop.VSEditor;

public sealed class ViewToggleOptionsFacade : IDisposable
{
	readonly IEditorOptions registry;

	public ViewToggleOptionsFacade(IEditorOptions registry)
	{
		this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
		registry.OptionChanged += OnRegistryOptionChanged;
	}

	/// <summary>Raised with the old property name when a mapped option changes, whoever changed it.</summary>
	public event PropertyChangedEventHandler PropertyChanged;

	public bool ShowLineNumbers
	{
		get => registry.GetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId);
		set => registry.SetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId, value);
	}

	public bool EnableChangeMarkerMargin
	{
		get => registry.GetOptionValue(DefaultTextViewHostOptions.ChangeTrackingId);
		set => registry.SetOptionValue(DefaultTextViewHostOptions.ChangeTrackingId, value);
	}

	public bool CtrlClickGoToDefinition
	{
		get => registry.GetOptionValue(DefaultTextViewOptions.ClickGoToDefEnabledId);
		set => registry.SetOptionValue(DefaultTextViewOptions.ClickGoToDefEnabledId, value);
	}

	public bool MouseWheelZoom
	{
		get => registry.GetOptionValue(DefaultTextViewOptions.EnableMouseWheelZoomId);
		set => registry.SetOptionValue(DefaultTextViewOptions.EnableMouseWheelZoomId, value);
	}

	/// <summary>Gives the registry the IDE's defaults where they differ from the editor's (line numbers are on). Call before stored settings load.</summary>
	public static void SeedDefaults(IEditorOptions registry, bool showLineNumbers)
	{
		using var facade = new ViewToggleOptionsFacade(registry) { ShowLineNumbers = showLineNumbers };
	}

	public void Dispose() => registry.OptionChanged -= OnRegistryOptionChanged;

	void OnRegistryOptionChanged(object sender, EditorOptionChangedEventArgs e)
	{
		switch (e.OptionId)
		{
			case DefaultTextViewHostOptions.LineNumberMarginName: Raise(nameof(ShowLineNumbers)); break;
			case DefaultTextViewHostOptions.ChangeTrackingName: Raise(nameof(EnableChangeMarkerMargin)); break;
			case DefaultTextViewOptions.ClickGoToDefEnabledName: Raise(nameof(CtrlClickGoToDefinition)); break;
			case DefaultTextViewOptions.EnableMouseWheelZoomName: Raise(nameof(MouseWheelZoom)); break;
		}
	}

	void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
