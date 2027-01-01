using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>A Properties-pad descriptor for a host-published <c>Brush</c> editor row.</summary>
public interface IBrushProperty
{
	DesignerBrushInfo? Brush { get; }
	IReadOnlyList<string> BrushResourceKeys { get; }
	/// <summary>The in-scope Color resources a solid brush may reference (empty when unsupported).</summary>
	IReadOnlyList<string> ColorResourceKeys => Array.Empty<string>();
	/// <summary>What the property can take; a framework or a property with fewer kinds says so.</summary>
	BrushKinds Kinds => BrushKinds.All;
	/// <summary>For a framework whose colors have names: the colors of those <see cref="BrushResourceKeys"/> that are names. The resources
	/// tab shows them with their color and leaves out the system brushes of WPF.</summary>
	IReadOnlyList<NamedBrushColor> NamedColors => Array.Empty<NamedBrushColor>();
}

public sealed record NamedBrushColor(string Name, Color Color);

/// <summary>The Properties pad's selected object, which commits an edited brush.</summary>
public interface IBrushEditorHost
{
	void SetBrush(string propertyName, DesignerBrushInfo brush);
}

/// <summary>Optionally implemented by a brush editor host: the designer's last rendered frame,
/// which the brush editor's eyedropper samples (the design, not the screen, so it needs no OS
/// screen-capture permission and picks exactly what the user is designing).</summary>
public interface IDesignFrameSource
{
	BitmapSource? DesignFrame { get; }
}

/// <summary>Optionally implemented by a brush editor host: the project images, relative to the
/// designed document, that the brush editor's image tab offers.</summary>
public interface IImageSourceCandidates
{
	IReadOnlyList<string> ImageSourceCandidates { get; }
}

/// <summary>Reads one pixel of a design frame as an unpremultiplied color.</summary>
public static class BrushEyedropper
{
	/// <summary>The color at fractional position (<paramref name="u"/>, <paramref name="v"/>) in
	/// 0-1 of <paramref name="frame"/>, or null for an unsupported pixel format or a point outside.</summary>
	public static Color? Sample(BitmapSource frame, double u, double v)
	{
		if (frame == null || !(u >= 0 && u <= 1 && v >= 0 && v <= 1)
			|| frame.Format != PixelFormats.Pbgra32 && frame.Format != PixelFormats.Bgra32)
			return null;
		var x = Math.Min(frame.PixelWidth - 1, (int)(u * frame.PixelWidth));
		var y = Math.Min(frame.PixelHeight - 1, (int)(v * frame.PixelHeight));
		var pixel = new byte[4];
		frame.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
		byte b = pixel[0], g = pixel[1], r = pixel[2], a = pixel[3];
		if (frame.Format == PixelFormats.Pbgra32 && a is > 0 and < 255) {
			byte Unpremultiply(byte c) => (byte)Math.Min(255, (int)Math.Round(c * 255.0 / a));
			(r, g, b) = (Unpremultiply(r), Unpremultiply(g), Unpremultiply(b));
		}
		return Color.FromArgb(a, r, g, b);
	}
}

/// <summary>
/// The shared flow behind a <c>Brush</c> Properties-pad row: open <see cref="BrushEditorDialog"/>
/// (or a test edit) over the row's brush and commit only an accepted, changed brush.
/// </summary>
public static class BrushEditing
{
	// DevFlow supplies an edit script instead of the modal dialog, as for the items editor.
	public static Func<BrushEditModel, bool>? TestEdit { get; set; }
	public static Exception? TestException { get; set; }

	public sealed record ScriptedEditResult(bool Success, string? Error, DesignerBrushInfo? Before, DesignerBrushInfo? After, bool Committed);

	/// <summary>
	/// Applies an edit script to a model, as a user would in the dialog: ';'-separated
	/// <c>kind:&lt;Null|Solid|LinearGradient|RadialGradient&gt;</c>, <c>color:&lt;color&gt;</c> (the
	/// solid color or selected stop), <c>add:&lt;offset&gt;</c>, <c>select:&lt;i&gt;</c>,
	/// <c>offset:&lt;i&gt;:&lt;offset&gt;</c>, <c>remove:&lt;i&gt;</c>, <c>reverse</c>,
	/// <c>opacity:&lt;0-1&gt;</c>, <c>start:x,y</c>, <c>end:x,y</c>, <c>center:x,y</c>,
	/// <c>origin:x,y</c>, <c>radius:x,y</c>, <c>mapping:&lt;mode&gt;</c>, <c>spread:&lt;method&gt;</c>,
	/// <c>resource:&lt;key&gt;</c>,
	/// or <c>cancel</c>. Returns false for cancel; throws for an unknown or rejected step.
	/// </summary>
	public static bool ApplyScript(BrushEditModel model, string script)
	{
		static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
		static (double, double) Pair(string text)
		{
			var parts = text.Split(',');
			return parts.Length == 2 ? (Number(parts[0]), Number(parts[1])) : throw new ArgumentException("Expected x,y: " + text);
		}
		foreach (var step in (script ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
			var parts = step.Split(':', 3);
			var argument = parts.Length > 1 ? parts[1] : "";
			var ok = true;
			switch (parts[0]) {
				case "cancel":
					return false;
				case "kind": model.SetKind(argument); break;
				case "resource": ok = model.SelectResource(argument); break;
				case "system": ok = model.SelectSystemResource(argument); break;
				case "color-resource": ok = model.SelectColorResource(argument); break;
				case "image": ok = model.SetImage(step.Substring("image:".Length)); break;
				case "stretch": ok = model.SetStretch(argument); break;
				// tile:<Setting>:<value>, e.g. tile:TileMode:Tile or tile:Viewport:0,0,0.5,0.5
				case "tile": ok = parts.Length > 2 && model.SetTileSetting(argument, parts[2]); break;
				// transform:<Transform|RelativeTransform>:<transform edit steps separated by '|'>, e.g.
				// transform:RelativeTransform:add:Rotate|set:0:Angle:45 (the steps of TransformEditing.ApplyScript)
				case "transform": {
					var transformModel = new TransformEditModel(argument == "RelativeTransform" ? model.RelativeTransform : model.Transform);
					ok = parts.Length > 2 && TransformEditing.ApplyScript(transformModel, parts[2].Replace('|', ';')) && model.SetTransform(argument, transformModel.ToOps());
					break;
				}
				case "color":
					ok = BrushEditModel.TryParseColor(step.Substring("color:".Length), out var color);
					if (ok) model.SelectedColor = color;
					break;
				case "add": model.AddStop(Number(argument)); break;
				case "select": ok = model.SelectStop(int.Parse(argument, CultureInfo.InvariantCulture)); break;
				case "offset": ok = parts.Length > 2 && model.SetStopOffset(int.Parse(argument, CultureInfo.InvariantCulture), Number(parts[2])); break;
				case "remove": ok = model.RemoveStop(int.Parse(argument, CultureInfo.InvariantCulture)); break;
				case "reverse": model.Reverse(); break;
				case "opacity": model.Opacity = Number(argument); break;
				case "start": (model.StartX, model.StartY) = Pair(argument); break;
				case "end": (model.EndX, model.EndY) = Pair(argument); break;
				case "center": (model.CenterX, model.CenterY) = Pair(argument); break;
				case "origin": (model.OriginX, model.OriginY) = Pair(argument); break;
				case "radius": (model.RadiusX, model.RadiusY) = Pair(argument); break;
				case "mapping": model.MappingMode = argument; break;
				case "spread": model.SpreadMethod = argument; break;
				default: throw new ArgumentException("Unknown brush edit step: " + step);
			}
			if (!ok)
				throw new ArgumentException("Brush edit step was rejected: " + step);
		}
		return true;
	}

	/// <summary>Clicks a rendered brush "…" button with <paramref name="script"/> applied in place
	/// of the modal dialog, exercising the real button handler and commit path (DevFlow seam).</summary>
	public static ScriptedEditResult RunScriptedEdit(ButtonBase button, string script)
	{
		DesignerBrushInfo? before = null;
		DesignerBrushInfo? after = null;
		var committed = false;
		TestException = null;
		TestEdit = model => {
			before = model.ToInfo();
			if (!ApplyScript(model, script))
				return false;
			after = model.ToInfo();
			committed = model.IsChanged;
			return true;
		};
		try {
			button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		} finally {
			TestEdit = null;
		}
		return TestException != null
			? new ScriptedEditResult(false, TestException.Message, before, after, false)
			: new ScriptedEditResult(true, null, before, after, committed);
	}

	/// <summary>Runs the editor for <paramref name="descriptor"/> on <paramref name="instance"/>
	/// (the row's own selected object). Failures go to <paramref name="reportError"/>, or to
	/// <see cref="TestException"/> while a test edit is active.</summary>
	public static void Edit(object? instance, PropertyDescriptor? descriptor, Window? owner, Action<Exception> reportError)
	{
		try {
			if (descriptor == null || BrushTarget.Of(instance, descriptor) is not { } target)
				throw new InvalidOperationException("The brush editor is not hosted by a designer Properties pad.");
			var model = target.CreateModel();
			var accepted = TestEdit != null
				? TestEdit(model)
				: new BrushEditorDialog(model, descriptor.DisplayName, target.Kinds) { Owner = DialogOwner.ActiveOr(owner), DesignFrame = target.DesignFrame }.ShowDialog() == true;
			if (accepted && model.IsChanged)
				target.Commit(model.ToInfo());
		} catch (Exception exception) {
			if (TestEdit != null) {
				TestException = exception;
				return;
			}
			reportError(exception);
		}
	}
}

/// <summary>The brush editor as a dialog, for a pad that shows no editor area: the rows in alphabetical order.</summary>
public sealed class BrushEditorDialog : Window
{
	readonly BrushEditorPanel editor;

	/// <summary>The design frame the eyedropper samples; without one there is no eyedropper.</summary>
	public BitmapSource? DesignFrame { get => editor.DesignFrame; set => editor.DesignFrame = value; }

	public BrushEditorDialog(BrushEditModel model, string propertyName, BrushKinds kinds = BrushKinds.All)
	{
		editor = new BrushEditorPanel(model, kinds);
		Title = DesignerText.EditTitle(propertyName);
		SizeToContent = SizeToContent.WidthAndHeight;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		ResizeMode = ResizeMode.NoResize;
		var preview = new Border { Height = 36, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0) };
		void ShowPreview() => preview.Background = model.ToPreviewBrush() ?? Brushes.Transparent;
		editor.Edited += (_, _) => ShowPreview();
		ShowPreview();
		var ok = new Button { Content = DesignerText.Button("Global.OKButtonText", "OK"), IsDefault = true, MinWidth = 75, Margin = new Thickness(0, 0, 6, 0) };
		ok.Click += (_, _) => DialogResult = true;
		var cancel = new Button { Content = DesignerText.Button("Global.CancelButtonText", "Cancel"), IsCancel = true, MinWidth = 75 };
		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
		footer.Children.Add(ok);
		footer.Children.Add(cancel);
		var root = new StackPanel { Margin = new Thickness(10), Width = 300 };
		root.Children.Add(editor);
		root.Children.Add(preview);
		root.Children.Add(footer);
		Content = root;
		SetResourceReference(BackgroundProperty, "ToolWindowBackground");
	}
}
