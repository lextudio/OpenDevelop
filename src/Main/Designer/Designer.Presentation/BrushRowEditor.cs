// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>
/// A brush row of the Properties pad: a bar of the brush over the whole cell, as in Visual Studio, with the name of a resource or
/// the kind of a brush that a bar cannot show. A click asks the pad to open its brush editor below the rows
/// (<see cref="OpenEvent"/>). Where nothing answers, because the pad shows a search or the order of the alphabet, the dialog opens.
/// </summary>
public sealed class BrushRowEditor : Button
{
	public const string ButtonName = "EditBrushButton";

	public static readonly RoutedEvent OpenEvent = EventManager.RegisterRoutedEvent("Open", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(BrushRowEditor));

	readonly Func<object?> instance;
	readonly PropertyDescriptor descriptor;
	readonly Action<Exception> reportError;

	public BrushRowEditor(Func<object?> instance, PropertyDescriptor descriptor, string? valueText, Action<Exception> reportError)
	{
		(this.instance, this.descriptor, this.reportError) = (instance, descriptor, reportError);
		Name = ButtonName;
		ToolTip = valueText;
		Padding = new Thickness(2);
		HorizontalContentAlignment = HorizontalAlignment.Stretch;
		var target = BrushTarget.Of(instance(), descriptor);
		var model = target?.CreateModel();
		var text = model == null ? valueText : target!.IsMixed ? "" : model.Kind switch {
			BrushEditModel.NullKind when !target.Kinds.HasFlag(BrushKinds.NoBrush) => "",
			BrushEditModel.NullKind => DesignerText.Get("Designer.Brush.NoBrush", "No brush"),
			BrushEditModel.SolidKind or BrushEditModel.LinearKind or BrushEditModel.RadialKind => "",
			BrushEditModel.ResourceKind or BrushEditModel.SystemKind or BrushEditModel.ColorResourceKind => model.ResourceKey,
			_ => DesignerText.BrushKind(model.Kind, model.Kind)
		};
		var content = new DockPanel { MinHeight = 14 };
		if (!string.IsNullOrEmpty(text)) {
			var name = new TextBlock { Text = text, Margin = new Thickness(5, 0, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis };
			DockPanel.SetDock(name, Dock.Right);
			content.Children.Add(name);
		}
		content.Children.Add(new Border { MinWidth = 16, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Background = model?.ToPreviewBrush() ?? Brushes.Transparent });
		Content = content;
		Click += (_, _) => Open();
	}

	/// <summary>The name of the row's descriptor.</summary>
	public string PropertyName => descriptor.Name;

	void Open()
	{
		var open = new RoutedEventArgs(OpenEvent, this);
		if (BrushEditing.TestEdit == null) RaiseEvent(open);
		if (!open.Handled) BrushEditing.Edit(instance(), descriptor, Window.GetWindow(this), reportError);
	}
}
