// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The old indentation settings (ConvertTabsToSpaces, IndentationSize, UseSmartIndentation) as names for values that
// live in the option registry. Registries here are private so a test cannot disturb another; the one end-to-end test
// that goes through the shared registry restores what it changes.

using System;
using System.Collections.Generic;
using System.Linq;

using AvalonEditing = ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Document;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;
using Microsoft.VisualStudio.Text.Operations;
using Xunit;

namespace LeXtudio.OpenDevelop.VSEditor.Tests;

public sealed class IndentationOptionsFacadeTests
{
	static AvalonEditorOptionsFactoryService NewFactory() =>
		new(AvalonEditorOptionsFactoryService.DiscoverDefinitions(typeof(EditorOptionDefinition).Assembly, typeof(DefaultTextViewOptions).Assembly));

	static (AvalonEditorOptionsFactoryService factory, IndentationOptionsFacade facade) NewFacade()
	{
		var factory = NewFactory();
		return (factory, new IndentationOptionsFacade(factory.GlobalOptions));
	}

	#region Mapping

	[Fact]
	public void The_Facade_Reads_And_Writes_The_Registry()
	{
		var (factory, facade) = NewFacade();

		facade.ConvertTabsToSpaces = false;
		Assert.False(factory.GlobalOptions.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId));

		factory.GlobalOptions.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, true);
		Assert.True(facade.ConvertTabsToSpaces);
	}

	[Fact]
	public void IndentationSize_Drives_Both_The_Indent_Size_And_The_Tab_Size()
	{
		var (factory, facade) = NewFacade();

		facade.IndentationSize = 2;

		Assert.Equal(2, factory.GlobalOptions.GetOptionValue(DefaultOptions.IndentSizeOptionId));
		Assert.Equal(2, factory.GlobalOptions.GetOptionValue(DefaultOptions.TabSizeOptionId));
		Assert.Equal(2, facade.IndentationSize);
	}

	[Fact]
	public void IndentationSize_Reports_The_Indent_Size_When_The_Tab_Size_Differs()
	{
		var (factory, facade) = NewFacade();
		factory.GlobalOptions.SetOptionValue(DefaultOptions.IndentSizeOptionId, 4);
		factory.GlobalOptions.SetOptionValue(DefaultOptions.TabSizeOptionId, 8);

		Assert.Equal(4, facade.IndentationSize);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-3)]
	public void IndentationSize_Below_One_Is_Rejected_And_Changes_Nothing(int value)
	{
		var (factory, facade) = NewFacade();
		facade.IndentationSize = 3;

		Assert.Throws<ArgumentOutOfRangeException>(() => facade.IndentationSize = value);

		Assert.Equal(3, factory.GlobalOptions.GetOptionValue(DefaultOptions.IndentSizeOptionId));
		Assert.Equal(3, factory.GlobalOptions.GetOptionValue(DefaultOptions.TabSizeOptionId));
	}

	[Fact]
	public void UseSmartIndentation_Is_True_Only_For_The_Smart_Style()
	{
		var (factory, facade) = NewFacade();
		var global = factory.GlobalOptions;

		global.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.Smart);
		Assert.True(facade.UseSmartIndentation);

		global.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.Block);
		Assert.False(facade.UseSmartIndentation);

		global.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.None);
		Assert.False(facade.UseSmartIndentation);
	}

	[Fact]
	public void Setting_UseSmartIndentation_Maps_To_Smart_Or_Block_And_Leaves_None_Alone()
	{
		var (factory, facade) = NewFacade();
		var global = factory.GlobalOptions;

		facade.UseSmartIndentation = true;
		Assert.Equal(IndentingStyle.Smart, global.GetOptionValue(DefaultOptions.IndentStyleId));

		facade.UseSmartIndentation = false;
		Assert.Equal(IndentingStyle.Block, global.GetOptionValue(DefaultOptions.IndentStyleId));

		// A false must not turn "no automatic indentation" into block indentation.
		global.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.None);
		facade.UseSmartIndentation = false;
		Assert.Equal(IndentingStyle.None, global.GetOptionValue(DefaultOptions.IndentStyleId));
	}

	#endregion

	#region Defaults

	[Fact]
	public void The_Registry_Defaults_Are_The_Editor_Defaults_And_Seeding_Replaces_Them()
	{
		var factory = NewFactory();
		var global = factory.GlobalOptions;
		Assert.True(global.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId));
		Assert.Equal(IndentingStyle.Block, global.GetOptionValue(DefaultOptions.IndentStyleId));

		IndentationOptionsFacade.SeedDefaults(global, convertTabsToSpaces: false, indentationSize: 4, useSmartIndentation: true);

		using var facade = new IndentationOptionsFacade(global);
		Assert.False(facade.ConvertTabsToSpaces);
		Assert.Equal(4, facade.IndentationSize);
		Assert.True(facade.UseSmartIndentation);
	}

	[Fact]
	public void Seeded_Values_Are_Seen_By_Every_Derived_Option_Set_Until_It_Overrides_Them()
	{
		var factory = NewFactory();
		IndentationOptionsFacade.SeedDefaults(factory.GlobalOptions, false, 4, true);
		var view = factory.CreateOptions();

		Assert.False(view.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId));

		view.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, true);
		using var facade = new IndentationOptionsFacade(factory.GlobalOptions);
		facade.ConvertTabsToSpaces = false;

		Assert.True(view.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId));
		Assert.False(facade.ConvertTabsToSpaces);
	}

	#endregion

	#region Change notification

	[Fact]
	public void A_Change_Made_On_The_Registry_Side_Raises_The_Old_Property_Name()
	{
		var (factory, facade) = NewFacade();
		var raised = new List<string>();
		facade.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
		var global = factory.GlobalOptions;

		global.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, false);
		global.SetOptionValue(DefaultOptions.IndentSizeOptionId, 6);
		global.SetOptionValue(DefaultOptions.TabSizeOptionId, 6);
		global.SetOptionValue(DefaultOptions.IndentStyleId, IndentingStyle.Smart);

		Assert.Equal(new[] { "ConvertTabsToSpaces", "IndentationSize", "IndentationSize", "UseSmartIndentation" }, raised);
	}

	[Fact]
	public void Setting_The_Size_Raises_One_Notification_And_Only_If_It_Changed()
	{
		var (_, facade) = NewFacade();
		var raised = new List<string>();
		facade.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

		facade.IndentationSize = 2;
		facade.IndentationSize = 2;
		facade.IndentationSize = 8;

		Assert.Equal(new[] { "IndentationSize", "IndentationSize" }, raised);
	}

	[Fact]
	public void Options_That_Are_Not_Mapped_Raise_Nothing()
	{
		var (factory, facade) = NewFacade();
		var raised = new List<string>();
		facade.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

		factory.GlobalOptions.SetOptionValue(DefaultTextViewOptions.UseVirtualSpaceId, true);

		Assert.Empty(raised);
	}

	[Fact]
	public void A_Disposed_Facade_Stops_Listening()
	{
		var (factory, facade) = NewFacade();
		var raised = new List<string>();
		facade.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
		facade.Dispose();

		factory.GlobalOptions.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, false);

		Assert.Empty(raised);
	}

	#endregion

	#region End to end through the shared registry

	[Xunit.UIFactAttribute]
	public void The_Indent_Operation_Follows_A_Setting_Changed_Through_The_Facade()
	{
		var global = AvalonEditorOptionsFactoryService.Default.GlobalOptions;
		using var facade = new IndentationOptionsFacade(global);
		bool tabs = facade.ConvertTabsToSpaces;
		int size = facade.IndentationSize;
		try
		{
			facade.ConvertTabsToSpaces = false;
			Assert.Equal("\tabc", Indent("abc"));

			facade.ConvertTabsToSpaces = true;
			facade.IndentationSize = 2;
			Assert.Equal("  abc", Indent("abc"));
		}
		finally
		{
			facade.ConvertTabsToSpaces = tabs;
			facade.IndentationSize = size;
		}
	}

	static string Indent(string text)
	{
		var document = new TextDocument(text);
		var buffer = AvalonTextBufferRegistry.GetOrCreate(document, AvalonContentTypeRegistry.Text);
		var textArea = new AvalonEditing.TextArea { Document = document };
		var view = AvalonTextViewRegistry.GetOrCreate(buffer, textArea);
		var operations = (AvalonEditorOperations)new AvalonEditorOperationsFactoryService().GetEditorOperations(view);
		textArea.Caret.Offset = 0;
		Assert.True(operations.Indent());
		return textArea.Document.Text;
	}

	#endregion
}
