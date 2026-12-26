// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>
	/// A Windows Forms color as the solid brush that the shared brush editor edits. The design host sends and takes the text of the
	/// color's type converter. A system or web color keeps its name, a system color for the user's theme.
	/// </summary>
	public static class FormsColors
	{
		static readonly TypeConverter converter = TypeDescriptor.GetConverter(typeof(Color));

		/// <summary>The system colors, then the web colors, each in the order of their names, as the names that a color can have.</summary>
		public static IReadOnlyList<NamedBrushColor> Named { get; } = Enum.GetValues<KnownColor>().Select(Color.FromKnownColor)
			.OrderBy(color => !color.IsSystemColor).ThenBy(color => color.Name, StringComparer.Ordinal)
			.Select(color => new NamedBrushColor(color.Name, System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B))).ToArray();
		public static IReadOnlyList<string> Names { get; } = Named.Select(color => color.Name).ToArray();

		/// <summary>No brush for an empty color, and for a text that is no color.</summary>
		public static DesignerBrushInfo ToBrush(string? value)
		{
			Color color;
			try {
				color = string.IsNullOrWhiteSpace(value) ? Color.Empty : (Color)converter.ConvertFromInvariantString(value)!;
			} catch (Exception exception) when (exception is ArgumentException or FormatException or NotSupportedException || exception.InnerException is FormatException) {
				color = Color.Empty;
			}
			return color.IsEmpty ? new DesignerBrushInfo { Kind = BrushEditModel.NullKind }
				: color.IsKnownColor ? new DesignerBrushInfo { Kind = BrushEditModel.ResourceKind, ResourceKey = color.Name }
				: new DesignerBrushInfo { Kind = BrushEditModel.SolidKind, Color = string.Create(CultureInfo.InvariantCulture, $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}") };
		}

		public static string ToText(DesignerBrushInfo brush)
		{
			if (brush.Kind == BrushEditModel.ResourceKind && Names.Contains(brush.ResourceKey)) return brush.ResourceKey;
			if (brush.Kind == BrushEditModel.SolidKind && BrushEditModel.TryParseColor(brush.Color, out var color))
				return converter.ConvertToInvariantString(Color.FromArgb(color.A, color.R, color.G, color.B))!;
			throw new ArgumentException("Not a Windows Forms color: " + brush.Kind, nameof(brush));
		}
	}
}
