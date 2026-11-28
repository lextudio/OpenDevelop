// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.Collections.Generic;

using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;
using Xunit;

namespace LeXtudio.OpenDevelop.VSEditor.Tests;

public sealed class ViewToggleOptionsFacadeTests
{
	static (AvalonEditorOptionsFactoryService factory, ViewToggleOptionsFacade facade) NewFacade()
	{
		var factory = new AvalonEditorOptionsFactoryService(
			AvalonEditorOptionsFactoryService.DiscoverDefinitions(typeof(EditorOptionDefinition).Assembly, typeof(DefaultTextViewOptions).Assembly));
		return (factory, new ViewToggleOptionsFacade(factory.GlobalOptions));
	}

	[Fact]
	public void Each_Setting_Reads_And_Writes_Its_Registry_Option()
	{
		var (factory, facade) = NewFacade();
		var g = factory.GlobalOptions;

		facade.ShowLineNumbers = true;
		Assert.True(g.GetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId));
		g.SetOptionValue(DefaultTextViewHostOptions.ChangeTrackingId, false);
		Assert.False(facade.EnableChangeMarkerMargin);
		facade.CtrlClickGoToDefinition = false;
		Assert.False(g.GetOptionValue(DefaultTextViewOptions.ClickGoToDefEnabledId));
		g.SetOptionValue(DefaultTextViewOptions.EnableMouseWheelZoomId, false);
		Assert.False(facade.MouseWheelZoom);
	}

	[Fact]
	public void A_Change_From_Either_Side_Raises_The_Old_Name()
	{
		var (factory, facade) = NewFacade();
		var names = new List<string>();
		facade.PropertyChanged += (_, e) => names.Add(e.PropertyName);

		facade.MouseWheelZoom = false;
		factory.GlobalOptions.SetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId, true);

		Assert.Equal(new[] { "MouseWheelZoom", "ShowLineNumbers" }, names);
	}

	[Fact]
	public void SeedDefaults_Turns_Line_Numbers_On()
	{
		var (factory, _) = NewFacade();
		Assert.False(factory.GlobalOptions.GetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId));
		ViewToggleOptionsFacade.SeedDefaults(factory.GlobalOptions, showLineNumbers: true);
		Assert.True(factory.GlobalOptions.GetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId));
	}
}
