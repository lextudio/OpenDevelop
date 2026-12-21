using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>
	/// A color for an extension's classification style, as VisualStudio.Extensibility's <c>UIColor</c>: an RGB value, or a
	/// Windows system color, which OpenDevelop does not resolve (the text keeps the editor's color).
	/// </summary>
	public sealed record UIColor
	{
		UIColor(byte r, byte g, byte b)
		{
			R = r;
			G = g;
			B = b;
			IsRgb = true;
		}

		UIColor(uint sysColorIndex)
		{
			SysColorIndex = sysColorIndex;
		}

		public UIColor(UIColor original)
		{
			ArgumentNullException.ThrowIfNull(original);
			R = original.R;
			G = original.G;
			B = original.B;
			IsRgb = original.IsRgb;
			SysColorIndex = original.SysColorIndex;
		}

		internal bool IsRgb { get; }
		internal byte R { get; }
		internal byte G { get; }
		internal byte B { get; }
		internal uint SysColorIndex { get; }

		public static UIColor Rgb(byte red, byte green, byte blue) => new(red, green, blue);

		/// <summary>The Windows system color with this <c>GetSysColor</c> index.</summary>
		public static UIColor SysColor(uint index) => new(index);

		/// <summary>An RGB color written as <c>0xRRGGBB</c>.</summary>
		public static implicit operator UIColor(uint rgb) => Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

		/// <summary>Windows system colors, by their <c>GetSysColor</c> index.</summary>
		public static class SysColors
		{
			public static UIColor COLOR_3DFACE { get; } = SysColor(15);
			public static UIColor COLOR_BTNTEXT { get; } = SysColor(18);
			public static UIColor COLOR_GRAYTEXT { get; } = SysColor(17);
			public static UIColor COLOR_HIGHLIGHT { get; } = SysColor(13);
			public static UIColor COLOR_HIGHLIGHTTEXT { get; } = SysColor(14);
			public static UIColor COLOR_HOTLIGHT { get; } = SysColor(26);
			public static UIColor COLOR_WINDOW { get; } = SysColor(5);
			public static UIColor COLOR_WINDOWTEXT { get; } = SysColor(8);
		}

		/// <summary>The red, green and blue of an RGB color; false for a system color.</summary>
		public bool TryGetRgb(out byte red, out byte green, out byte blue)
		{
			(red, green, blue) = (R, G, B);
			return IsRgb;
		}

		/// <summary>The <c>GetSysColor</c> index of a system color; false for an RGB color.</summary>
		public bool TryGetSysColor(out uint index)
		{
			index = SysColorIndex;
			return !IsRgb;
		}
	}

	/// <summary>An editor color theme, as VisualStudio.Extensibility's <c>Theme</c>.</summary>
	public readonly struct Theme : IEquatable<Theme>
	{
		Theme(string id)
		{
			this.id = id;
		}

		/// <summary>The theme's id: a known name or a GUID.</summary>
		public string Id => id ?? string.Empty;

		readonly string? id;

		/// <summary>The themes OpenDevelop tells apart: a light and a dark editor background.</summary>
		public static class KnownValues
		{
			public static Theme Light { get; } = new("Light");
			public static Theme Dark { get; } = new("Dark");
		}

		/// <summary>A theme by its GUID; OpenDevelop draws only <see cref="KnownValues"/>.</summary>
		public static Theme Custom(Guid id) => new(id.ToString("D"));

		public static implicit operator Theme(Guid id) => Custom(id);

		public static implicit operator string(Theme theme) => theme.Id;

		public bool Equals(Theme other) => string.Equals(other.Id, Id, StringComparison.OrdinalIgnoreCase);

		public override bool Equals(object? obj) => obj is Theme other && Equals(other);

		public static bool operator ==(Theme left, Theme right) => left.Equals(right);

		public static bool operator !=(Theme left, Theme right) => !left.Equals(right);

		public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Id);

		public override string ToString() => Id;
	}

	/// <summary>The colors of a classification in one theme, as VisualStudio.Extensibility's <c>ClassificationColors</c>.</summary>
	public readonly struct ClassificationColors
	{
		public ClassificationColors(UIColor? foregroundColor, UIColor? backgroundColor)
		{
			ForegroundColor = foregroundColor;
			BackgroundColor = backgroundColor;
		}

		/// <summary>The text color; null keeps the editor's.</summary>
		public UIColor? ForegroundColor { get; }

		/// <summary>The background color; null draws none.</summary>
		public UIColor? BackgroundColor { get; }
	}

	/// <summary>How classified text is drawn, as VisualStudio.Extensibility's <c>TextStyle</c>.</summary>
	[Flags]
	public enum TextStyle
	{
		None = 0,
		Bold = 1,
		Italic = 2,
	}

	/// <summary>A font family by name (VS's TextFontFamily); the IDE resolves it through its font service.</summary>
	public readonly struct TextFontFamily : IEquatable<TextFontFamily>
	{
		public TextFontFamily(string name) => Name = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A font family needs a name.", nameof(name)) : name;

		public string Name { get; }

		public static implicit operator TextFontFamily(string name) => new(name);

		public bool Equals(TextFontFamily other) => Name == other.Name;

		public override bool Equals(object? obj) => obj is TextFontFamily other && Equals(other);

		public override int GetHashCode() => Name?.GetHashCode() ?? 0;

		public override string ToString() => Name ?? string.Empty;
	}

	/// <summary>
	/// How text of an extension's classification type is drawn, as VisualStudio.Extensibility's <c>ClassificationStyle</c>.
	/// OpenDevelop draws <see cref="ThemedColors"/> for the light and dark themes with their opacities, <see cref="TextStyle"/>,
	/// <see cref="FontFamily"/> and <see cref="FontSize"/>; a user-visible style is listed on Text Editor > Fonts and Colors.
	/// </summary>
	public sealed class ClassificationStyle
	{
		public ClassificationStyle(string displayName)
		{
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		public string DisplayName { get; }

		/// <summary>The colors per theme; the light colors serve a dark theme that has none, and the reverse.</summary>
		public Dictionary<Theme, ClassificationColors> ThemedColors { get; init; } = new();

		public TextStyle TextStyle { get; init; }

		/// <summary>The text's size in points (VS's FontSize); null for the editor's.</summary>
		public double? FontSize { get; init; }

		/// <summary>The text's font family (VS's FontFamily); null for the editor's.</summary>
		public TextFontFamily? FontFamily { get; init; }

		public double? ForegroundOpacity { get; init; }

		public double? BackgroundOpacity { get; init; }

		public bool IsUserVisible { get; init; } = true;

		/// <summary>The colors for a light or dark editor, falling back to the other theme's.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public ClassificationColors? ColorsFor(bool dark)
		{
			Theme wanted = dark ? Theme.KnownValues.Dark : Theme.KnownValues.Light;
			Theme other = dark ? Theme.KnownValues.Light : Theme.KnownValues.Dark;
			return ThemedColors.TryGetValue(wanted, out ClassificationColors colors) ? colors
				: ThemedColors.TryGetValue(other, out colors) ? colors : null;
		}
	}

	/// <summary>
	/// An extension's own classification type with its style, as VisualStudio.Extensibility's
	/// <c>ClassificationTypeConfiguration</c>. Declare it as a [Contribution] static property of a class in the extension's
	/// assembly, as VS does, and tag text with <see cref="ClassificationType.Custom"/> of its name; or tag text with
	/// <see cref="ClassificationType.FromConfiguration"/> directly. A type without colors of its own is drawn as its first
	/// parent classification.
	/// </summary>
	public sealed class ClassificationTypeConfiguration
	{
		static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClassificationTypeConfiguration> contributed = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// Registers the [Contribution] static <see cref="ClassificationTypeConfiguration"/> properties of
		/// <paramref name="assembly"/>; the host calls it when it initializes the assembly's extension. The first
		/// registration of a name wins, as one classification type has one style in the editor.
		/// </summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static void RegisterContributions(System.Reflection.Assembly assembly)
		{
			if (assembly == null)
				throw new ArgumentNullException(nameof(assembly));
			Type[] types;
			try {
				types = assembly.GetTypes();
			} catch (System.Reflection.ReflectionTypeLoadException ex) {
				types = Array.FindAll(ex.Types, t => t != null)!;
			}
			foreach (Type type in types) {
				foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)) {
					// The attribute first: the type of an unrelated property may be in an assembly this application does not ship.
					if (!property.IsDefined(typeof(ContributionAttribute), inherit: false)
					    || property.PropertyType != typeof(ClassificationTypeConfiguration) || property.GetIndexParameters().Length != 0)
						continue;
					if (property.GetValue(null) is ClassificationTypeConfiguration configuration)
						contributed.TryAdd(configuration.Name, configuration);
				}
			}
		}

		/// <summary>The contributed configuration named <paramref name="name"/>, or null.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static ClassificationTypeConfiguration? Find(string name)
			=> name != null && contributed.TryGetValue(name, out ClassificationTypeConfiguration? configuration) ? configuration : null;

		public ClassificationTypeConfiguration(string name)
		{
			Name = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A classification name is required.", nameof(name)) : name;
		}

		public string Name { get; }

		public ClassificationStyle? Style { get; init; }

		public ClassificationType[] ParentClassifications { get; init; } = Array.Empty<ClassificationType>();
	}

	/// <summary>The dash pattern of a text marker's border, as VisualStudio.Extensibility's <c>PenDashStyle</c>.</summary>
	public readonly record struct PenDashStyle(string Name)
	{
		public static PenDashStyle Solid { get; } = new("solid");
		public static PenDashStyle Dash { get; } = new("dash");
		public static PenDashStyle Dot { get; } = new("dot");
		public static PenDashStyle DashDot { get; } = new("dashDot");
		public static PenDashStyle DashDotDot { get; } = new("dashDotDot");

		public override string ToString() => Name ?? "solid";
	}

	/// <summary>The colors of a text marker in one theme, as VisualStudio.Extensibility's <c>TextMarkerColors</c>.</summary>
	public readonly struct TextMarkerColors
	{
		public TextMarkerColors(UIColor? backgroundColor, UIColor? borderColor)
		{
			BackgroundColor = backgroundColor;
			BorderColor = borderColor;
		}

		/// <summary>The background color; null draws none.</summary>
		public UIColor? BackgroundColor { get; }

		/// <summary>The border color; null draws no border.</summary>
		public UIColor? BorderColor { get; }
	}

	/// <summary>
	/// An extension's own text marker style, as VisualStudio.Extensibility's <c>TextMarkerStyleConfiguration</c>; tag text
	/// with it through the <see cref="TextMarkerTag"/> constructor that takes a style. OpenDevelop draws the background of
	/// <see cref="ThemedColors"/> for the light and dark themes and a box in the border color, with
	/// <see cref="BorderThickness"/> and <see cref="BorderDashStyle"/>; markers with a higher <see cref="ZIndex"/> are drawn
	/// above the others. <see cref="IsUserVisible"/> is kept: OpenDevelop has no user-editable list of marker styles.
	/// </summary>
	public sealed class TextMarkerStyleConfiguration
	{
		public TextMarkerStyleConfiguration(string name, string displayName)
		{
			Name = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A text marker style name is required.", nameof(name)) : name;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		public string Name { get; }

		public string DisplayName { get; }

		/// <summary>The colors per theme; the light colors serve a dark theme that has none, and the reverse.</summary>
		public Dictionary<Theme, TextMarkerColors> ThemedColors { get; init; } = new();

		public double? BorderThickness { get; init; }

		public PenDashStyle BorderDashStyle { get; init; } = PenDashStyle.Solid;

		public int ZIndex { get; init; }

		public bool IsUserVisible { get; init; } = true;

		/// <summary>The colors for a light or dark editor, falling back to the other theme's.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public TextMarkerColors? ColorsFor(bool dark)
		{
			Theme wanted = dark ? Theme.KnownValues.Dark : Theme.KnownValues.Light;
			Theme other = dark ? Theme.KnownValues.Light : Theme.KnownValues.Dark;
			return ThemedColors.TryGetValue(wanted, out TextMarkerColors colors) ? colors
				: ThemedColors.TryGetValue(other, out colors) ? colors : null;
		}
	}
}
