using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ScrollBehaviorTests : IClassFixture<SharedToolboxThreadFixture>
{
	readonly SharedToolboxThreadFixture ui;

	public ScrollBehaviorTests(SharedToolboxThreadFixture ui)
	{
		this.ui = ui;
	}

	/// <summary>A chat message is a document that does not scroll itself: the wheel over it belongs to the message list.</summary>
	[Theory]
	[InlineData(ScrollBarVisibility.Disabled, true)]
	[InlineData(ScrollBarVisibility.Auto, false)]
	public void Wheel_over_a_document_reaches_the_list_only_when_the_document_does_not_scroll(ScrollBarVisibility visibility, bool passedOn)
	{
		ui.Invoke(() => {
			var viewer = new FlowDocumentScrollViewer {
				Document = new FlowDocument(new Paragraph(new Run("message"))),
				VerticalScrollBarVisibility = visibility,
			};
			var list = new Border { Child = viewer };
			ScrollBehavior.SetStickToEnd(list, true); // a view that uses ScrollBehavior turns the rule on
			int delta = 0;
			list.AddHandler(UIElement.MouseWheelEvent, new MouseWheelEventHandler((_, e) => delta += e.Delta));

			var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
			viewer.RaiseEvent(wheel);

			Assert.Equal(passedOn, wheel.Handled);
			Assert.Equal(passedOn ? -120 : 0, delta);
		});
	}

	/// <summary>An extension's integer sets integer and floating-point properties, and a view can write it.</summary>
	[Fact]
	public void A_remote_integer_binds_to_the_number_the_property_takes()
	{
		ui.Invoke(() => {
			var remote = (RemoteDataContext.RemoteObject)Activator.CreateInstance(typeof(RemoteDataContext.RemoteObject),
				BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { 1 }, null)!;
			typeof(RemoteDataContext.RemoteObject).GetMethod("Define", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(remote, new object[] { "Number", 5, true });
			var list = new ListBox { DataContext = remote };
			list.SetBinding(ScrollBehavior.ItemIndexProperty, new Binding("Number"));
			list.SetBinding(FrameworkElement.WidthProperty, new Binding("Number"));
			var box = new TextBox { DataContext = remote };
			box.SetBinding(TextBox.TextProperty, new Binding("Number") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
			Assert.Equal((5, 5.0, "5"), (ScrollBehavior.GetItemIndex(list), list.Width, box.Text));

			remote.Set("Number", 7);
			Assert.Equal((7, 7.0, "7"), (ScrollBehavior.GetItemIndex(list), list.Width, box.Text));

			box.Text = "9";
			Assert.Equal(9, remote.Get("Number"));
		});
	}
}
