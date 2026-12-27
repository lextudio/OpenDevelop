#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Controls;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The template of the rows in the Projects pad, without a window. A plain TextBox stands for the box of a name.</summary>
public class ProjectBrowserRowTests
{
	[UIFact]
	public void A_row_shows_the_box_instead_of_the_name_during_an_edit()
	{
		var node = new ProjectBrowserNodeModel("Form1.cs", "/x/Form1.cs", false, ProjectBrowserNodeKind.File);
		var row = (FrameworkElement)LoadRowTemplate().LoadContent();
		row.DataContext = node;

		Assert.Equal((false, true), Shown());
		node.Edit = new InPlaceNameEdit("Form1.cs", 5, _ => null, _ => node.Edit = null);
		Assert.Equal((true, false), Shown());
		node.Edit.Cancel();
		Assert.Equal((false, true), Shown());

		(bool Box, bool Name) Shown()
		{
			Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
			row.Measure(new Size(500, 100));
			row.Arrange(new Rect(0, 0, 500, 100));
			row.UpdateLayout(); // a measured row does not measure again for its children alone
			var panel = Assert.Single(((Panel)row).Children.OfType<StackPanel>());
			var box = Assert.Single(panel.Children.OfType<ContentPresenter>());
			var name = Assert.Single(panel.Children.OfType<TextBlock>());
			return (box.DesiredSize.Width > 0, name.DesiredSize.Width > 0);
		}
	}

	static DataTemplate LoadRowTemplate()
	{
		XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
		var view = XDocument.Load(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Services", "ProjectBrowserView.xaml"));
		var template = view.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "ProjectBrowserNodeRow");
		var presentation = template.Name.Namespace;
		template.Attribute(x + "Key")!.Remove();
		template.Add(new XAttribute(XNamespace.Xmlns + "x", x)); // {x:Null} in an attribute
		template.Elements().Single().Attribute("MouseLeftButtonDown")!.Remove();
		var editor = template.Descendants().Single(e => e.Name.LocalName == "InPlaceNameEditor");
		editor.ReplaceWith(new XElement(presentation + "TextBox", new XAttribute("MinWidth", 80)));
		return (DataTemplate)XamlReader.Parse(template.ToString());
	}
}
