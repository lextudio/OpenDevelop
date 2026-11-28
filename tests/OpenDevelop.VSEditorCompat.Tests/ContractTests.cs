// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// Behaviour of the contract members that the lextudio/vs-editor-api package declares beyond what the MIT
// snapshot had (doc/technotes/vs-editor-api-gap.md). A signature says a member exists; these tests say what it
// does. Each expectation comes from the public API documentation, or from the member's own parameter names
// where the documentation is ambiguous (CompareExchange).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using AvalonEditing = ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Document;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;
using Microsoft.VisualStudio.Utilities;
using Xunit;

namespace LeXtudio.OpenDevelop.VSEditor.Tests;

public sealed class ContractTests
{
	#region PropertyCollection.Exchange / CompareExchange

	[Fact]
	public void Exchange_Returns_Default_For_A_Missing_Key_Then_The_Previous_Value()
	{
		var properties = new PropertyCollection();

		Assert.Equal(0, properties.Exchange("count", 1));
		Assert.Equal(1, properties.Exchange("count", 2));
		Assert.True(properties.TryGetProperty("count", out int current));
		Assert.Equal(2, current);
	}

	[Fact]
	public void Exchange_Of_A_Reference_Type_Returns_Null_When_There_Was_No_Entry()
	{
		var properties = new PropertyCollection();

		Assert.Null(properties.Exchange<string>("name", "a"));
		Assert.Equal("a", properties.Exchange("name", "b"));
	}

	[Fact]
	public void CompareExchange_Replaces_Only_When_The_Entry_Equals_The_Comparand()
	{
		var properties = new PropertyCollection();
		properties.AddProperty("state", "idle");

		Assert.Equal("idle", properties.CompareExchange("state", "busy", "other"));
		Assert.Equal("idle", properties.GetProperty<string>("state"));

		Assert.Equal("idle", properties.CompareExchange("state", "busy", "idle"));
		Assert.Equal("busy", properties.GetProperty<string>("state"));
	}

	[Fact]
	public void CompareExchange_Treats_A_Missing_Entry_As_Default()
	{
		var properties = new PropertyCollection();

		// default(int) == 0 equals the comparand, so the entry is created and the original (default) is returned.
		Assert.Equal(0, properties.CompareExchange("n", 7, 0));
		Assert.Equal(7, properties.GetProperty<int>("n"));

		// A comparand that is not default leaves a missing entry missing.
		Assert.Equal(0, properties.CompareExchange("m", 9, 5));
		Assert.False(properties.ContainsProperty("m"));
	}

	[Fact]
	public void Exchange_Is_Atomic_Across_Threads()
	{
		var properties = new PropertyCollection();
		properties.AddProperty("total", 0);

		// Every thread adds 1 through a compare-exchange loop; a lost update would leave the total below 8000.
		System.Threading.Tasks.Parallel.For(0, 8, _ =>
		{
			for (int i = 0; i < 1000; i++)
			{
				int seen;
				do
				{
					seen = properties.GetProperty<int>("total");
				}
				while (properties.CompareExchange("total", seen + 1, seen) != seen);
			}
		});

		Assert.Equal(8000, properties.GetProperty<int>("total"));
	}

	#endregion

	#region NormalizedSpanCollection.Enumerator

	[Fact]
	public void The_Struct_Enumerator_Yields_The_Spans_In_Order_And_Can_Be_Reset()
	{
		var spans = new NormalizedSpanCollection(new[] { new Span(10, 2), new Span(0, 3), new Span(5, 1) });

		var enumerator = spans.GetEnumerator();
		var seen = new List<Span>();
		while (enumerator.MoveNext())
		{
			seen.Add(enumerator.Current);
		}

		Assert.Equal(new[] { new Span(0, 3), new Span(5, 1), new Span(10, 2) }, seen);
		Assert.False(enumerator.MoveNext());

		enumerator.Reset();
		Assert.True(enumerator.MoveNext());
		Assert.Equal(new Span(0, 3), enumerator.Current);
	}

	[Fact]
	public void The_Struct_Enumerator_Is_What_Foreach_Binds_To()
	{
		var spans = new NormalizedSpanCollection(new[] { new Span(0, 1), new Span(4, 2) });

		// A concrete-typed foreach must use the public struct GetEnumerator, and IEnumerable<Span> must still work.
		Assert.IsType<NormalizedSpanCollection.Enumerator>(spans.GetEnumerator());
		Assert.Equal(spans.ToList(), ((IEnumerable<Span>)spans).ToList());

		var viaForeach = new List<Span>();
		foreach (Span span in spans)
		{
			viaForeach.Add(span);
		}

		Assert.Equal(spans.ToList(), viaForeach);
	}

	[Fact]
	public void The_Struct_Enumerator_Current_Throws_Outside_The_Sequence()
	{
		var spans = new NormalizedSpanCollection(new Span(0, 1));

		var before = spans.GetEnumerator();
		Assert.Throws<InvalidOperationException>(() => before.Current);

		var after = spans.GetEnumerator();
		after.MoveNext();
		after.MoveNext();
		Assert.Throws<InvalidOperationException>(() => after.Current);
	}

	[Fact]
	public void The_Struct_Enumerator_Over_An_Empty_Collection_Has_Nothing_To_Move_To()
	{
		var enumerator = new NormalizedSpanCollection().GetEnumerator();

		Assert.False(enumerator.MoveNext());
	}

	#endregion

	#region SnapshotPoint.GetContainingLineNumber

	[Fact]
	public void GetContainingLineNumber_Matches_The_Containing_Line()
	{
		var buffer = AvalonTextBufferRegistry.GetOrCreate(new TextDocument("one\ntwo\nthree"), AvalonContentTypeRegistry.Text);
		var snapshot = buffer.CurrentSnapshot;

		foreach (int position in new[] { 0, 2, 3, 4, 7, 8, snapshot.Length })
		{
			var point = new SnapshotPoint(snapshot, position);
			Assert.Equal(point.GetContainingLine().LineNumber, point.GetContainingLineNumber());
		}
	}

	#endregion

	#region Option definitions (documented defaults and names)

	public static TheoryData<Type, object, string> DocumentedOptions => new()
	{
		{ typeof(EditingStateMarginEnabledOption), true, "EditingState/EditingStateEndingMargin" },
		{ typeof(EnableVerticalScrollingOption), true, "TextView/EnableVerticalScrolling" },
		{ typeof(IndentationCharacterMarginEnabled), true, "EditingState/IndentationCharacterMargin" },
		{ typeof(InsertModeMarginEnabled), true, "EditingState/InsertModeMargin" },
		{ typeof(IsInHighContrastThemeOption), false, "TextViewHost/IsInHighContrastTheme" },
		{ typeof(LineEndingMarginEnabled), true, "EditingState/LineEndingMargin" },
		{ typeof(LineSpacingOption), 1.0, "TextView/LineSpacing" },
		{ typeof(RowColMarginEnabled), true, "EditingState/RowColMargin" },
		{ typeof(SelectionStateMarginEnabled), true, "EditingState/SelectionStateMargin" },
		{ typeof(ShowBidirectionalTextControlCharactersOption), true, "TextView/ShowBidirectionalTextControlCharacters" },
		{ typeof(ShowErrorSquiggles), true, "TextView/ErrorSquiggles" },
		{ typeof(ShowNavigationBarOption), true, "TextViewHost/ShowNavigationBar" },
		{ typeof(ShowSelectionMatches), true, "TextView/SelectionMatches" },
		{ typeof(ShowZeroWidthCharactersOption), false, "TextView/ShowZeroWidthCharacters" },
		{ typeof(UpdateIndentationCharacterOption), false, "EditingState/UpdateIndentationCharacterOnEdit" },
		{ typeof(UseVisibleWhitespaceOnlyForSelection), false, "TextView/UseVisibleWhitespace/OnlyForSelection" },
		{ typeof(IndentingStyleOption), IndentingStyle.Block, "Tabs/IndentStyle" },
	};

	[Theory]
	[MemberData(nameof(DocumentedOptions))]
	public void Option_Definition_Has_The_Documented_Default_And_Name(Type definitionType, object expectedDefault, string expectedName)
	{
		var definition = (EditorOptionDefinition)Activator.CreateInstance(definitionType);

		Assert.Equal(expectedName, definition.Name);
		Assert.Equal(expectedName, definitionType.GetCustomAttribute<NameAttribute>().Name);
		Assert.Equal(expectedDefault, definition.DefaultValue);
		Assert.True(definition.ValueType.IsInstanceOfType(definition.DefaultValue));
	}

	static IEnumerable<Type> ConcreteOptionDefinitions()
	{
		var assemblies = new[] { typeof(EditorOptionDefinition).Assembly, typeof(DefaultTextViewOptions).Assembly };
		return assemblies
			.SelectMany(a => a.GetTypes())
			.Where(t => typeof(EditorOptionDefinition).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttribute<NameAttribute>() != null);
	}

	[Fact]
	public void Every_Option_Definition_Name_Equals_Its_Name_Attribute()
	{
		var definitions = ConcreteOptionDefinitions().ToList();

		// The package carries about 80 exported definitions; the scan must at least find the documented ones above.
		Assert.True(definitions.Count >= 70, $"expected the package's option definitions, found {definitions.Count}");
		foreach (var documented in DocumentedOptions.Select(row => row.Data.Item1))
		{
			Assert.Contains(documented, definitions);
		}

		var mismatches = new List<string>();
		foreach (var type in definitions)
		{
			var definition = (EditorOptionDefinition)Activator.CreateInstance(type, nonPublic: true);
			string declared = type.GetCustomAttribute<NameAttribute>().Name;
			if (!string.Equals(definition.Name, declared, StringComparison.Ordinal))
			{
				mismatches.Add($"{type.Name}: Key.Name '{definition.Name}' but [Name] '{declared}'");
			}
		}

		Assert.Empty(mismatches);
	}

	[Fact]
	public void Option_Names_Are_Unique_Across_The_Package()
	{
		var duplicates = ConcreteOptionDefinitions()
			.Select(t => ((EditorOptionDefinition)Activator.CreateInstance(t, nonPublic: true)).Name)
			.GroupBy(n => n, StringComparer.Ordinal)
			.Where(g => g.Count() > 1)
			.Select(g => g.Key)
			.ToList();

		Assert.Empty(duplicates);
	}

	#endregion

	#region TextViewExtensions.IsReadOnlyTextView

	static AvalonTextView CreateView(ITextViewRoleSet roles = null)
	{
		var document = new TextDocument("text");
		var buffer = AvalonTextBufferRegistry.GetOrCreate(document, AvalonContentTypeRegistry.Text);
		var textArea = new AvalonEditing.TextArea { Document = document };
		return AvalonTextViewRegistry.GetOrCreate(buffer, textArea, roles);
	}

	[Xunit.UIFactAttribute]
	public void An_Editable_View_Is_Not_Read_Only()
	{
		Assert.False(CreateView().IsReadOnlyTextView());
	}

	[Xunit.UIFactAttribute]
	public void A_View_Without_The_Editable_Role_Is_Read_Only()
	{
		var view = CreateView(new AvalonTextViewRoleSet(new[] { PredefinedTextViewRoles.Document }));

		Assert.True(view.IsReadOnlyTextView());
	}

	[Xunit.UIFactAttribute]
	public void Prohibiting_User_Input_Makes_An_Editable_View_Read_Only()
	{
		var view = CreateView();

		view.Options.SetOptionValue(DefaultTextViewOptions.ViewProhibitUserInputId, true);

		Assert.True(view.IsReadOnlyTextView());
	}

	[Xunit.UIFactAttribute]
	public void IsReadOnlyTextView_Ignores_The_Read_Only_State_Of_The_Buffer()
	{
		// Documented: "This method does not take into account whether the underlying ITextBuffer is read-only."
		var view = CreateView();
		using (var edit = view.TextBuffer.CreateReadOnlyRegionEdit())
		{
			edit.CreateReadOnlyRegion(new Span(0, 4));
			edit.Apply();
		}

		Assert.False(view.IsReadOnlyTextView());
	}

	#endregion

	#region Options fall back to the definition's default

	[Xunit.UIFactAttribute]
	public void A_View_Option_That_Was_Never_Set_Reads_The_Definition_Default()
	{
		var options = CreateView().Options;

		Assert.True(options.GetOptionValue(DefaultTextViewOptions.ShowErrorSquigglesId));
		Assert.Equal(1.0, options.GetOptionValue(DefaultTextViewOptions.LineSpacingOptionId));
		Assert.Equal(IndentingStyle.Block, options.GetOptionValue(DefaultOptions.IndentStyleId));
		Assert.False(options.GetOptionValue(DefaultTextViewOptions.ShowZeroWidthCharactersOptionId));
	}

	#endregion
}
