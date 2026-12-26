#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

using ICSharpCode.Core;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The arrow in the row of an event: it lists the methods that fit the event, and the chosen one becomes the handler as if its name was typed.
/// It is there only when the shown object is an <see cref="IEventHandlerCandidates"/> that knows its code.
/// </summary>
public sealed class EventHandlersButton : Button
{
	public EventHandlersButton()
	{
		// The rows are made anew for each object.
		Loaded += (_, _) => {
			Visibility = Candidates is { ListsEventHandlers: true } ? Visibility.Visible : Visibility.Collapsed;
			ToolTip = ResourceService.GetString("PropertyPad.ChooseEventHandler");
		};
	}

	/// <summary>The button of the row whose box has an element; null outside such a box.</summary>
	internal static EventHandlersButton? Beside(object element)
		=> element is TextBox { DataContext: EventItem } box && VisualTreeHelper.GetParent(box) is Panel row ? row.Children.OfType<EventHandlersButton>().FirstOrDefault() : null;

	PropertyGrid? Pad {
		get {
			DependencyObject? parent = this;
			while (parent != null && parent is not PropertyGrid) parent = VisualTreeHelper.GetParent(parent);
			return parent as PropertyGrid;
		}
	}

	IEventHandlerCandidates? Candidates => Pad?.SelectedObject as IEventHandlerCandidates;

	protected override void OnClick()
	{
		base.OnClick();
		Open();
	}

	internal async void Open()
	{
		try {
			if (await CreateListAsync() is { } list) list.IsOpen = true;
		} catch (Exception exception) {
			LoggingService.Error("Properties pad: the methods for an event were not found", exception);
		}
	}

	/// <summary>The list, or null when there is none or the pad shows another object by now.</summary>
	internal async Task<ContextMenu?> CreateListAsync()
	{
		if (DataContext is not EventItem item || Candidates is not { ListsEventHandlers: true } source) return null;
		var methods = await source.GetEventHandlersAsync(item.Name);
		if (Candidates != source || DataContext != item) return null;
		var list = new ContextMenu { PlacementTarget = VisualTreeHelper.GetParent(this) is Panel row ? row.Children.OfType<TextBox>().FirstOrDefault() : this, Placement = PlacementMode.Bottom, MaxHeight = 300 };
		foreach (var method in methods) {
			// As a text of its own, because a menu takes the _ in a name for the mark of a key.
			var entry = new MenuItem { Header = new TextBlock { Text = method }, IsChecked = method == item.HandlerName };
			entry.Click += (_, _) => Choose(item, method);
			list.Items.Add(entry);
		}
		if (methods.Count == 0)
			list.Items.Add(new MenuItem { Header = ResourceService.GetString("PropertyPad.NoEventHandlers"), IsEnabled = false });
		return list;
	}

	void Choose(EventItem item, string method)
	{
		// What was typed before, and not committed, is given up.
		if (VisualTreeHelper.GetParent(this) is Panel row)
			row.Children.OfType<TextBox>().FirstOrDefault()?.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
		item.HandlerName = method;
	}
}
