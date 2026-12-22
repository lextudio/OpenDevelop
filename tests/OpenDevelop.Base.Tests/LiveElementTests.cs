using System.Collections.ObjectModel;
using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Live Visual Tree and the Live Property Explorer take what was just read without losing what the user did.</summary>
public class LiveElementTests
{
	static LiveElement Element(int id, params LiveElement[] children)
	{
		var element = new LiveElement { Id = id, Type = "T" + id };
		foreach (var child in children)
			element.Children.Add(child);
		return element;
	}

	static ObservableCollection<LiveElement> Shown(params LiveElement[] read)
	{
		var shown = new ObservableCollection<LiveElement>();
		LiveElement.Merge(shown, read);
		return shown;
	}

	static LiveElement Find(IEnumerable<LiveElement> shown, int id) => LiveElement.Flatten(shown).Single(e => e.Id == id);

	static string Describe(IEnumerable<LiveElement> elements)
		=> string.Join(" ", elements.Select(e => e.Id + (e.Children.Count == 0 ? "" : "(" + Describe(e.Children) + ")")));

	[Fact]
	public void AnElementThatIsStillThere_KeepsItsRow()
	{
		var shown = Shown(Element(1, Element(2, Element(3)), Element(4)));
		var (window, second, third) = (shown[0], Find(shown, 2), Find(shown, 3));
		second.IsExpanded = true;
		third.IsSelected = true;

		LiveElement.Merge(shown, new[] { Element(1, Element(5), Element(2, Element(3), Element(6))) });

		Assert.Equal("1(5 2(3 6))", Describe(shown));
		Assert.Same(window, shown[0]);
		Assert.Same(second, Find(shown, 2));
		Assert.Same(third, Find(shown, 3));
		Assert.True(second.IsExpanded);
		Assert.True(third.IsSelected);
		Assert.Same(second, Find(shown, 6).Parent);
	}

	[Fact]
	public void ElementsInAnotherOrder_AreMoved()
	{
		var shown = Shown(Element(1, Element(2), Element(3), Element(4)));
		var fourth = Find(shown, 4);
		fourth.IsSelected = true;
		LiveElement.Merge(shown, new[] { Element(1, Element(4), Element(2), Element(5), Element(3)) });
		Assert.Equal("1(4 2 5 3)", Describe(shown));
		Assert.Same(fourth, Find(shown, 4));
		Assert.True(fourth.IsSelected);
	}

	[Fact]
	public void AnElementUnderAnotherParent_StaysExpandedAndSelected()
	{
		// As Just My XAML does when it is switched: the elements in between come and go
		var shown = Shown(Element(1, Element(2, Element(3))));
		Find(shown, 2).IsExpanded = true;
		Find(shown, 3).IsSelected = true;
		LiveElement.Merge(shown, new[] { Element(1, Element(9, Element(2, Element(8, Element(3))))) });
		Assert.Equal("1(9(2(8(3))))", Describe(shown));
		Assert.True(Find(shown, 2).IsExpanded);
		Assert.True(Find(shown, 3).IsSelected);
		Assert.Equal(new[] { 8, 2, 9, 1 }, Ancestors(Find(shown, 3)));
	}

	static IEnumerable<int> Ancestors(LiveElement element)
	{
		for (var parent = element.Parent; parent != null; parent = parent.Parent)
			yield return parent.Id;
	}

	[Fact]
	public void TheSelectedElementGoes_NothingIsSelected()
	{
		var shown = Shown(Element(1, Element(2, Element(3))));
		var third = Find(shown, 3);
		third.IsSelected = true;
		// The row is deselected before it is removed, or WPF selects its parent
		var selectedWhenRemoved = true;
		shown[0].Children.CollectionChanged += (_, _) => selectedWhenRemoved = third.IsSelected;
		LiveElement.Merge(shown, new[] { Element(1) });
		Assert.False(selectedWhenRemoved);
		Assert.DoesNotContain(LiveElement.Flatten(shown), e => e.IsSelected);
	}

	[Fact]
	public void ANewName_IsShown()
	{
		var shown = Shown(new LiveElement { Id = 1, Type = "Button" });
		var changed = new List<string?>();
		shown[0].PropertyChanged += (_, e) => changed.Add(e.PropertyName);
		LiveElement.Merge(shown, new[] { new LiveElement { Id = 1, Type = "Button", Name = "Ok", File = "A.xaml", Line = 3 } });
		Assert.Equal("Button \"Ok\"", shown[0].Text);
		Assert.Equal(("A.xaml", 3), (shown[0].File, shown[0].Line));
		Assert.Equal(new[] { "Text" }, changed);
	}

	static LiveProperty Property(string name, string? value, string source = "Default") => new(value, source) { Name = name };

	[Fact]
	public void Properties_FollowTheProgram_ButNotAValueBeingTyped()
	{
		var shown = new ObservableCollection<LiveProperty> { Property("Text", "a", "Local"), Property("Width", "1"), Property("Gone", "x") };
		var (text, width) = (shown[0], shown[1]);
		text.Text = "typed";

		LiveProperty.Merge(shown, new[] { Property("Width", "2", "Local"), Property("Text", "b", "Local"), Property("New", null) });

		Assert.Equal(new[] { "Text", "Width", "New" }, shown.Select(p => p.DisplayName));
		Assert.Same(text, shown[0]);
		Assert.Equal(("b", "typed", true), (text.Value, text.Text, text.IsBeingTyped));
		Assert.Equal(("2", "2", "Local", false), (width.Value, width.Text, width.Source, width.IsBeingTyped));

		// What the program made of the typed text replaces it
		text.Set("TYPED");
		Assert.Equal(("TYPED", false), (text.Text, text.IsBeingTyped));
	}

	[Fact]
	public void AnEmptyBox_IsNotATypedValue()
	{
		// WPF gives an empty box's text as "" where the program's value is null
		var property = Property("Tag", null);
		property.Text = "";
		Assert.False(property.IsBeingTyped);
	}
}
