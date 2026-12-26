#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The brush editor of a category in the Properties pad, below the brush rows of which one is open, as in the Brush category of
/// Visual Studio's XAML designers. Each complete change goes to the designer at once.
/// </summary>
public sealed class BrushArea : Border
{
	// A commit builds the rows anew: the open property outlasts that, and so does the editor, with its hue and its selected stop.
	static string? open;
	static BrushArea? current;

	readonly string property, elements;
	// What the designer has not shown yet. A quick user is ahead of it, and must not see an older brush come back.
	readonly Queue<string> sent = new();
	BrushTarget target;

	BrushArea(string property, BrushTarget target)
	{
		(this.property, this.target, elements) = (property, target, target.ElementNames);
		Padding = new Thickness(0, 4, 4, 6);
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
		Child = Editor;
	}

	public BrushEditorPanel Editor { get; }
	public string PropertyName => property;

	/// <summary>Another property is open, or none.</summary>
	internal static event EventHandler? OpenChanged;

	/// <summary>Opens the editor for a property, or closes it when it is open.</summary>
	internal static void Toggle(string propertyName)
	{
		open = open == propertyName ? null : propertyName;
		OpenChanged?.Invoke(null, EventArgs.Empty);
	}

	/// <summary>The editor for these rows and the row that it stands below; null when none of them is open.</summary>
	internal static (BrushArea Area, PropertyItem After)? For(IReadOnlyList<PropertyItem> rows)
	{
		var index = open == null ? -1 : rows.ToList().FindIndex(row => row.PropertyDescriptor?.Name == open);
		if (index < 0 || TargetOf(rows[index]) is not { } target) return null;
		// The brushes that follow stay together with it, so that the editor does not move from one to the next.
		var last = index;
		while (last + 1 < rows.Count && TargetOf(rows[last + 1]) != null) last++;
		if (current?.property == open && current.elements == target.ElementNames && current.StaysFor(target.CreateModel().Text))
			current.target = target;
		else
			current = new BrushArea(open!, target);
		return (current, rows[last]);
	}

	bool StaysFor(string text)
	{
		if (sent.Contains(text)) {
			while (sent.Dequeue() != text) { }
			return true;
		}
		sent.Clear();
		return text == Editor.Model.Text || Mouse.Captured is DependencyObject captured && IsAncestorOf(captured);
	}

	static BrushTarget? TargetOf(PropertyItem row) => BrushTarget.Of(row.Instance, row.PropertyDescriptor);
}
