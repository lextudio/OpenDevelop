using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Properties pad shows at its width in a new installation. In a child process, as for
/// <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class PropertyPadWidthTests
{
	[Fact]
	public void The_size_and_the_styles_of_a_font_have_room()
		=> WpfTestChild.Run("-method", "*PropertyPadWidthChildTests.The_size_and_the_styles_of_a_font_have_room");

	[Fact]
	public void The_search_ends_with_the_document_and_not_with_the_selection()
		=> WpfTestChild.Run("-method", "*PropertyPadWidthChildTests.The_search_ends_with_the_document_and_not_with_the_selection");
}

public sealed class PropertyPadWidthChildTests
{
	const double PadWidth = 250;

	sealed class FontEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem item)
			=> new FontValueEditor(item.PropertyName, new TextBoxEditor().ResolveEditor(item), () => item.Value as string, text => item.Value = text);
	}

	sealed class Element : CustomTypeDescriptor
	{
		public string Name = "button1", Type = "System.Windows.Forms.Button";
		[Editor(typeof(FontEditor), typeof(ITypeEditor))] public string Font { get; set; } = "Microsoft Sans Serif, 8.25pt";
		public override string GetClassName() => Type;
		public override string GetComponentName() => Name;
		public override PropertyDescriptorCollection GetProperties() => TypeDescriptor.GetProperties(this, true);
		public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => TypeDescriptor.GetProperties(this, attributes, true);
		public override object GetPropertyOwner(PropertyDescriptor? property) => this;
	}

	/// <summary>Loads elements without a window on the screen.</summary>
	sealed class NoWindow : PresentationSource
	{
		Visual root = null!;
		public override Visual RootVisual { get => root; set { var old = root; root = value; AddSource(); RootChanged(old, value); } }
		public override bool IsDisposed => false;
		protected override CompositionTarget GetCompositionTargetCore() => null!;
	}

	static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
	{
		if (parent is T self) yield return self;
		for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			foreach (var deeper in All<T>(VisualTreeHelper.GetChild(parent, i))) yield return deeper;
	}

	static void OnlyInChild()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by PropertyPadWidthTests in a fresh process.");
	}

	static (PropertyGrid Grid, Action Wait) Pad(object selected)
	{
		var grid = new PropertyGrid { IsCategorized = true, ShowSearchBox = true, AutoGenerateProperties = true, BorderThickness = new Thickness(0) };
		var root = new Border { Child = grid, Width = PadWidth, Height = 400 };
		root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme.Light.xaml", UriKind.Relative) });
		PropertyPadLook.Prepare(grid);
		grid.Loaded += (_, _) => PropertyCategoryPanel.Attach(grid);
		void Wait()
		{
			for (var pass = 0; pass < 10; pass++) {
				root.Measure(new Size(PadWidth, 400));
				root.Arrange(new Rect(0, 0, PadWidth, 400));
				root.UpdateLayout();
				Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
			}
		}
		Wait();
		_ = new NoWindow { RootVisual = root };
		Wait();
		grid.SelectedObject = selected;
		Wait();
		return (grid, Wait);
	}

	[UIFact]
	public void The_size_and_the_styles_of_a_font_have_room()
	{
		OnlyInChild();
		var (grid, wait) = Pad(new Element());
		var editor = All<FontValueEditor>(grid).Single();
		editor.Toggle.IsChecked = true;
		editor.Toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		wait();
		// To the toggle, which stands at the end of the row.
		var end = editor.Toggle.TranslatePoint(new Point(), editor).X;
		Assert.InRange(editor.Size.TranslatePoint(new Point(editor.Size.ActualWidth, 0), editor).X, 48, end);
		Assert.True(editor.Size.ActualWidth >= 60, "The size is " + editor.Size.ActualWidth + " wide.");
		Assert.Equal("8.25", editor.Size.Text);
		foreach (var style in editor.Styles)
			Assert.InRange(style.TranslatePoint(new Point(style.ActualWidth, 0), editor).X, 10, end);
	}

	[UIFact]
	public void The_search_ends_with_the_document_and_not_with_the_selection()
	{
		OnlyInChild();
		ICSharpCode.SharpDevelop.SD.InitializeForUnitTests();
		var type = typeof(PropertyPadLook).Assembly.GetType("ICSharpCode.SharpDevelop.Gui.PropertyPadViewModel", throwOnError: true)!;
		// The pad without the workbench that its constructor needs.
		var pad = RuntimeHelpers.GetUninitializedObject(type);
		var grid = new PropertyGrid();
		void Set(string field, object? value) => type.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(pad, value);
		Set("propertyGrid", grid);
		Set("keys", type.Assembly.GetType("ICSharpCode.SharpDevelop.Gui.PropertyPadKeys", throwOnError: true)!.GetMethod("Attach", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, [grid]));
		Set("contentPresenter", new ContentPresenter());
		Set("emptyContainer", new PropertyContainer(false));
		Set("subscribed", true);
		void Activate(PropertyContainer container) => type.GetMethod("SetActiveContainer", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pad, [container]);

		var (first, second) = (new PropertyContainer(false), new PropertyContainer(false));
		Activate(first);
		grid.Filter = "Font";
		first.SelectedObject = new Element();
		type.GetMethod("UpdateSelectedObjectIfActive")!.Invoke(pad, [first]);
		Assert.Same(first.SelectedObject, grid.SelectedObject);
		Activate(first);
		Assert.Equal("Font", grid.Filter);
		Activate(second);
		Assert.Equal("", grid.Filter);
	}
}
