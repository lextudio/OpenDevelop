#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Workbench;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The brush editor of a category in the Properties pad, directly below the row that is open, with a title that names the property. Each complete change goes to the designer at once.
/// </summary>
public sealed class BrushArea : Border
{
	// A commit builds the rows anew: the open property outlasts that, and so does the editor, with its hue and its selected stop.
	static string? open;
	static BrushArea? current;

	IInputElement? focused;
	readonly string property, elements;
	// What the designer has not shown yet. A quick user is ahead of it, and must not see an older brush come back.
	readonly Queue<string> sent = new();
	BrushTarget target;

	// An area that is kept while the grid builds its rows anew does not take the colors of another theme.
	readonly string theme = IdeThemeService.CurrentTheme;

	BrushArea(string property, BrushTarget target)
	{
		(this.property, this.target, elements) = (property, target, target.ElementNames);
		Margin = new Thickness(16, 0, 16, 6);
		BorderThickness = new Thickness(1);
		SetResourceReference(BorderBrushProperty, "Selection");
		SetResourceReference(TextElement.ForegroundProperty, "Foreground");
		Editor = new BrushEditorPanel(target.CreateModel(), target.Kinds) { DesignFrame = target.DesignFrame };
		Editor.Edited += (_, _) => {
			sent.Enqueue(Editor.Model.Text);
			try {
				this.target.Commit(Editor.Model.ToInfo());
			} catch (Exception exception) {
				sent.Clear();
				LoggingService.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		};
		Editor.Margin = new Thickness(6, 4, 6, 6);
		var close = new Button {
			Content = "✕", Width = PropertyPadLook.CellHeight, Height = PropertyPadLook.CellHeight,
			ToolTip = ResourceService.GetString("Global.CloseButtonText")
		};
		close.SetResourceReference(StyleProperty, "FlatButton");
		close.Click += (_, _) => Toggle(property);
		DockPanel.SetDock(close, Dock.Right);
		var name = new TextBlock {
			Text = DesignerText.Get("Designer.Brush.Title", "Brush") + ": " + property, FontWeight = FontWeights.SemiBold,
			Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
		};
		Child = new StackPanel { Children = { new DockPanel { Children = { close, name } }, Editor } };

		// A commit takes the area away for a moment, and the box in which the user goes on with it.
		GotKeyboardFocus += (_, e) => focused = e.NewFocus;
		LostKeyboardFocus += (_, _) => { if (PresentationSource.FromVisual(this) != null) focused = null; };
		Loaded += (_, _) => {
			if (focused != null && Keyboard.FocusedElement is null or Window) focused?.Focus();
		};
	}

	public BrushEditorPanel Editor { get; }
	/// <summary>The path of the row, see <see cref="PathOf"/>.</summary>
	public string PropertyName => property;

	/// <summary>The names of the rows in which an element of the grid stands, the outer one first: "FlatAppearance.BorderColor".</summary>
	internal static string PathOf(DependencyObject element)
	{
		var names = new List<string>();
		for (DependencyObject? parent = element; parent is not (null or PropertyGrid); parent = VisualTreeHelper.GetParent(parent))
			if (parent is PropertyItem { PropertyDescriptor: { } descriptor }) names.Insert(0, descriptor.Name);
		return string.Join('.', names);
	}

	/// <summary>Another property is open, or none.</summary>
	internal static event EventHandler? OpenChanged;

	/// <summary>Opens the editor for a property, or closes it when it is open.</summary>
	internal static void Toggle(string path)
	{
		open = open == path ? null : path;
		OpenChanged?.Invoke(null, EventArgs.Empty);
	}

	/// <summary>The editor for these rows and the row that it stands below; null when none of them is open.</summary>
	internal static (BrushArea Area, PropertyItem After)? For(IReadOnlyList<PropertyItem> rows)
	{
		var index = open == null ? -1 : rows.ToList().FindIndex(row => PathOf(row) == open);
		if (index < 0 || TargetOf(rows[index]) is not { } target) return null;
		if (current?.property == open && current.theme == IdeThemeService.CurrentTheme && current.elements == target.ElementNames && current.StaysFor(target.CreateModel()))
			current.target = target;
		else
			current = new BrushArea(open!, target);
		return (current, rows[index]);
	}

	bool StaysFor(BrushEditModel shown)
	{
		var texts = shown.Texts;
		if (sent.Any(texts.Contains)) {
			while (!texts.Contains(sent.Dequeue())) { }
			return true;
		}
		sent.Clear();
		return texts.Contains(Editor.Model.Text) || Mouse.Captured is DependencyObject captured && IsAncestorOf(captured);
	}

	static BrushTarget? TargetOf(PropertyItem row) => BrushTarget.Of(row.Instance, row.PropertyDescriptor);
}
