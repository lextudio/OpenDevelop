using System.Windows.Controls;
using System.Windows.Documents;
using System.Xml;
using ICSharpCode.WpfDesign.Designer;
using ICSharpCode.WpfDesign.Designer.Xaml;
using Xunit;

namespace OpenDevelop.XamlDom.Tests;

public sealed class InlineTextUndoTests
{
	/// <summary>A text beside inlines, and the space between two of them, is no design item. Undo has to put it back all the same.</summary>
	[Fact]
	public void TheTextBesideInlines_ComesBackWithUndo() => StaRunner.Run(() => {
		var surface = new DesignSurface();
		var xaml = "<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>Hello <Run>one</Run>\n<Run>two</Run></TextBlock>";
		surface.LoadDesigner(XmlReader.Create(new StringReader(xaml)), new XamlLoadSettings());
		var root = surface.DesignContext.RootItem;
		string Text() => string.Concat(((TextBlock)root.Component).Inlines.Cast<Run>().Select(run => run.Text));
		var inlines = root.Properties["Inlines"].CollectionElements;
		Assert.Equal("Hello one two", Text());

		inlines.RemoveAt(2);
		Assert.Equal("Hello onetwo", Text());
		surface.Undo();
		Assert.Equal("Hello one two", Text());

		inlines.Clear();
		Assert.Equal("", Text());
		while (surface.CanUndo())
			surface.Undo();
		Assert.Equal("Hello one two", Text());
		return 0;
	});
}