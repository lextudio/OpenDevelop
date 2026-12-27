using System;
using System.Linq;
using System.Windows;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The boxes of the Application page of the project options stand in line.</summary>
public sealed class ApplicationSettingsLayoutTests
{
	[Fact]
	public void The_boxes_of_the_application_page_are_aligned()
		=> WpfTestChild.Run("-method", "*ApplicationSettingsLayoutChildTests.The_boxes_of_the_application_page_are_aligned");
}

public sealed class ApplicationSettingsLayoutChildTests
{
	[UIFact]
	public void The_boxes_of_the_application_page_are_aligned()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by ApplicationSettingsLayoutTests in a fresh process.");
		var panel = new ApplicationSettings();
		var page = (FrameworkElement)panel.Content;
		panel.Content = null;
		page.Measure(new Size(640, 600));
		page.Arrange(new Rect(0, 0, 640, 600));
		page.UpdateLayout();

		Rect Bounds(string name)
		{
			var box = (FrameworkElement)panel.FindName(name);
			return new Rect(box.TranslatePoint(new Point(), page), box.RenderSize);
		}
		var boxes = new[] { "assemblyNameTextBox", "rootNamespaceTextBox", "startupObjectComboBox", "applicationIconTextBox", "applicationManifestComboBox", "win32ResourceFileTextBox" };
		Assert.True(Bounds("assemblyNameTextBox").Width > 200);
		var right = Assert.Single(boxes.Select(name => Math.Round(Bounds(name).Right, 1)).Distinct());
		Assert.InRange(right, 400, 640);

		var (type, start) = (Bounds("outputTypeComboBox"), Bounds("startupObjectComboBox"));
		Assert.Equal((type.Top, type.Height), (start.Top, start.Height));
		Assert.Equal(Bounds("assemblyNameTextBox").Left, type.Left);
	}
}
