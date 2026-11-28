// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// IEditorOptions / IEditorOptionsFactoryService semantics. Each expectation mirrors the MIT-licensed reference
// implementation in microsoft/vs-editor-api (src/Editor/Text/Impl/EditorOptions): defaults come from the
// definitions, undefined names and wrong types throw, the global options are the root and cannot be cleared,
// and changes flow from a parent to the derived options that do not override them.

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.AvalonEdit.Document;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;
using Xunit;

namespace LeXtudio.OpenDevelop.VSEditor.Tests;

public sealed class EditorOptionsTests
{
	static readonly EditorOptionKey<int> PositiveKey = new("Test/Positive");
	static readonly EditorOptionKey<bool> FlagKey = new("Test/Flag");

	sealed class PositiveInt : EditorOptionDefinition<int>
	{
		public override EditorOptionKey<int> Key => PositiveKey;
		public override int Default => 1;
		public override bool IsValid(ref int proposedValue) => proposedValue > 0;
	}

	sealed class Flag : EditorOptionDefinition<bool>
	{
		public override EditorOptionKey<bool> Key => FlagKey;
		public override bool Default => true;
	}

	static AvalonEditorOptionsFactoryService NewFactory() =>
		new(new EditorOptionDefinition[] { new PositiveInt(), new Flag() });

	#region Defaults

	[Fact]
	public void Global_Options_Return_The_Definition_Default()
	{
		var global = NewFactory().GlobalOptions;

		Assert.Equal(1, global.GetOptionValue(PositiveKey));
		Assert.True(global.GetOptionValue(FlagKey));
		Assert.Equal(1, (int)global.GetOptionValue("Test/Positive"));
	}

	[Fact]
	public void The_Default_Registry_Knows_The_Contract_Options()
	{
		var global = AvalonEditorOptionsFactoryService.Default.GlobalOptions;

		Assert.True(global.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId));
		Assert.Equal(4, global.GetOptionValue(DefaultOptions.IndentSizeOptionId));
		Assert.Equal(4, global.GetOptionValue(DefaultOptions.TabSizeOptionId));
		Assert.True(global.SupportedOptions.Count() >= 70);
	}

	#endregion

	#region Errors

	[Fact]
	public void An_Undefined_Option_Name_Throws_On_Get_And_Set()
	{
		var options = NewFactory().CreateOptions();

		Assert.Throws<ArgumentException>(() => options.GetOptionValue("No/Such"));
		Assert.Throws<ArgumentException>(() => options.GetOptionValue<bool>("No/Such"));
		Assert.Throws<ArgumentException>(() => options.SetOptionValue("No/Such", true));
		Assert.False(options.IsOptionDefined("No/Such", localScopeOnly: false));
	}

	[Fact]
	public void Requesting_An_Incompatible_Type_Throws()
	{
		var options = NewFactory().CreateOptions();

		Assert.Throws<InvalidOperationException>(() => options.GetOptionValue<string>("Test/Flag"));
		Assert.Equal(true, options.GetOptionValue<object>("Test/Flag"));
	}

	[Fact]
	public void Setting_A_Value_Of_The_Wrong_Type_Or_Null_Throws()
	{
		var options = NewFactory().CreateOptions();

		Assert.Throws<ArgumentException>(() => options.SetOptionValue("Test/Flag", "yes"));
		Assert.Throws<ArgumentNullException>(() => options.SetOptionValue("Test/Flag", null));
	}

	[Fact]
	public void A_Value_That_Fails_Validation_Is_Rejected_And_Not_Stored()
	{
		var options = NewFactory().CreateOptions();

		Assert.Throws<ArgumentException>(() => options.SetOptionValue(PositiveKey, -5));

		Assert.Equal(1, options.GetOptionValue(PositiveKey));
		options.SetOptionValue(PositiveKey, 9);
		Assert.Equal(9, options.GetOptionValue(PositiveKey));
	}

	[Fact]
	public void Two_Definitions_With_The_Same_Name_Are_An_Error()
	{
		Assert.Throws<InvalidOperationException>(() =>
			new AvalonEditorOptionsFactoryService(new EditorOptionDefinition[] { new Flag(), new Flag() }));
	}

	[Fact]
	public void Definitions_Cannot_Be_Added_After_The_Options_Exist()
	{
		var factory = NewFactory();
		_ = factory.GlobalOptions;

		Assert.Throws<InvalidOperationException>(() => factory.Register(new PositiveInt()));
	}

	#endregion

	#region Parent chain

	[Fact]
	public void A_Derived_Option_Set_Reads_Through_To_Its_Parent_Until_It_Overrides()
	{
		var factory = NewFactory();
		var parent = factory.CreateOptions();
		var child = factory.CreateOptions();
		child.Parent = parent;

		parent.SetOptionValue(PositiveKey, 5);
		Assert.Equal(5, child.GetOptionValue(PositiveKey));

		child.SetOptionValue(PositiveKey, 7);
		parent.SetOptionValue(PositiveKey, 6);
		Assert.Equal(7, child.GetOptionValue(PositiveKey));

		Assert.True(child.ClearOptionValue(PositiveKey));
		Assert.Equal(6, child.GetOptionValue(PositiveKey));
	}

	[Fact]
	public void IsOptionDefined_LocalScopeOnly_Means_Set_On_This_Instance()
	{
		var factory = NewFactory();
		var options = factory.CreateOptions();

		Assert.True(options.IsOptionDefined(PositiveKey, localScopeOnly: false));
		Assert.False(options.IsOptionDefined(PositiveKey, localScopeOnly: true));

		options.SetOptionValue(PositiveKey, 3);
		Assert.True(options.IsOptionDefined(PositiveKey, localScopeOnly: true));

		// Every option with a definition is defined for the root.
		Assert.True(factory.GlobalOptions.IsOptionDefined(PositiveKey, localScopeOnly: true));
		// A typed key must match the definition's value type.
		Assert.False(options.IsOptionDefined(new EditorOptionKey<string>("Test/Positive"), localScopeOnly: false));
	}

	[Fact]
	public void The_Global_Options_Cannot_Be_Cleared_Or_Reparented()
	{
		var factory = NewFactory();
		var global = factory.GlobalOptions;
		global.SetOptionValue(PositiveKey, 4);

		Assert.False(global.ClearOptionValue(PositiveKey));
		Assert.Equal(4, global.GetOptionValue(PositiveKey));
		Assert.Throws<InvalidOperationException>(() => global.Parent = factory.CreateOptions());
	}

	[Fact]
	public void Parent_Cannot_Be_Itself_Null_Foreign_Or_A_Cycle()
	{
		var factory = NewFactory();
		var a = factory.CreateOptions();
		var b = factory.CreateOptions();
		b.Parent = a;

		Assert.Throws<ArgumentException>(() => a.Parent = a);
		Assert.Throws<ArgumentNullException>(() => a.Parent = null);
		Assert.Throws<ArgumentException>(() => a.Parent = NewFactory().CreateOptions());
		Assert.Throws<ArgumentException>(() => a.Parent = b);
	}

	[Fact]
	public void Reparenting_Reports_Only_The_Options_Whose_Value_Changed()
	{
		var factory = NewFactory();
		var oldParent = factory.CreateOptions();
		var newParent = factory.CreateOptions();
		oldParent.SetOptionValue(PositiveKey, 2);
		newParent.SetOptionValue(PositiveKey, 8);
		var child = factory.CreateOptions();
		child.Parent = oldParent;

		var changed = new List<string>();
		child.OptionChanged += (_, e) => changed.Add(e.OptionId);
		child.Parent = newParent;

		Assert.Equal(new[] { "Test/Positive" }, changed);
	}

	#endregion

	#region Change notification

	[Fact]
	public void OptionChanged_Is_Raised_Only_When_The_Value_Actually_Changes()
	{
		var options = NewFactory().CreateOptions();
		var changed = new List<string>();
		options.OptionChanged += (_, e) => changed.Add(e.OptionId);

		options.SetOptionValue(PositiveKey, 1);
		options.SetOptionValue(PositiveKey, 2);
		options.SetOptionValue(PositiveKey, 2);
		options.ClearOptionValue(PositiveKey);

		Assert.Equal(new[] { "Test/Positive", "Test/Positive" }, changed);
	}

	[Fact]
	public void A_Parent_Change_Reaches_Derived_Options_That_Do_Not_Override_It()
	{
		var factory = NewFactory();
		var parent = factory.CreateOptions();
		var inheriting = factory.CreateOptions();
		var overriding = factory.CreateOptions();
		inheriting.Parent = parent;
		overriding.Parent = parent;
		overriding.SetOptionValue(PositiveKey, 50);

		var inheritingSaw = new List<string>();
		var overridingSaw = new List<string>();
		inheriting.OptionChanged += (_, e) => inheritingSaw.Add(e.OptionId);
		overriding.OptionChanged += (_, e) => overridingSaw.Add(e.OptionId);

		parent.SetOptionValue(PositiveKey, 3);

		Assert.Equal(new[] { "Test/Positive" }, inheritingSaw);
		Assert.Empty(overridingSaw);
	}

	#endregion

	#region Scope

	[Fact]
	public void GetOptions_Returns_The_Same_Instance_For_The_Same_Scope()
	{
		var factory = AvalonEditorOptionsFactoryService.Default;
		var buffer = AvalonTextBufferRegistry.GetOrCreate(new TextDocument("x"), AvalonContentTypeRegistry.Text);

		Assert.Same(factory.GetOptions(buffer), factory.GetOptions(buffer));
		Assert.Same(factory.GlobalOptions, factory.GetOptions(buffer).GlobalOptions);
		Assert.Same(factory.GlobalOptions, factory.GetOptions(buffer).Parent);
	}

	[Fact]
	public void A_View_Only_Option_Is_Not_Supported_In_A_Buffer_Scope()
	{
		var factory = AvalonEditorOptionsFactoryService.Default;
		var buffer = AvalonTextBufferRegistry.GetOrCreate(new TextDocument("x"), AvalonContentTypeRegistry.Text);
		var bufferOptions = factory.GetOptions(buffer);

		Assert.DoesNotContain(bufferOptions.SupportedOptions, d => d.Name == DefaultTextViewOptions.ShowErrorSquigglesName);
		Assert.False(bufferOptions.IsOptionDefined(DefaultTextViewOptions.ShowErrorSquigglesId, localScopeOnly: false));
		Assert.Throws<ArgumentException>(() => bufferOptions.GetOptionValue(DefaultTextViewOptions.ShowErrorSquigglesId));

		// A scope-less set sees every option, the global ones included.
		Assert.Contains(factory.GlobalOptions.SupportedOptions, d => d.Name == DefaultTextViewOptions.ShowErrorSquigglesName);
	}

	#endregion
}
