// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>A drop-down of hundreds of entries that loads only those in view.</summary>
public static class LongDropDown
{
	/// <summary>Call before adding a DropDownOpened handler that fills the list.</summary>
	public static void Prepare(ComboBox combo)
	{
		combo.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
		VirtualizingPanel.SetIsVirtualizing(combo, true);
		ScrollViewer.SetCanContentScroll(combo, true);
		// The ComboBox template of the IDE's themes does not apply MaxDropDownHeight: the list gets as high as the screen, and with
		// entries of different heights, such as fonts, it then creates every one of them, which takes seconds.
		combo.DropDownOpened += (_, _) => {
			if (combo.Template?.FindName("DropDownScrollViewer", combo) is ScrollViewer viewer) viewer.MaxHeight = combo.MaxDropDownHeight;
		};
	}
}
