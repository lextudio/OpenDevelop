using System;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// An image the IDE shows, as VisualStudio.Extensibility's <c>ImageMoniker</c>: an IDE image resource by name. The
	/// <see cref="KnownValues"/> carry VS's KnownMonikers names and name the IDE's copies of the Visual Studio 2026 Image
	/// Library glyphs (<c>KnownMonikers.&lt;Name&gt;</c>); the 75 names the library has no image for show none. A string
	/// converts implicitly, so <c>Icon = "Icons.16x16.Find"</c> still names a resource.
	/// </summary>
	public readonly partial struct ImageMoniker : IEquatable<ImageMoniker>
	{
		readonly string? name;

		ImageMoniker(string name) => this.name = name;

		/// <summary>The IDE image resource's name, for example <c>Icons.16x16.Find</c>; empty for none.</summary>
		public string Name => name ?? string.Empty;

		/// <summary>
		/// An IDE image resource by name (VS's Custom names an image of the extension's own Images folder, which
		/// OpenDevelop add-ins register as IDE resources).
		/// </summary>
		public static ImageMoniker Custom(string name)
			=> string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("An image name is required.", nameof(name)) : new ImageMoniker(name);

		public static implicit operator ImageMoniker(string name) => Custom(name);

		/// <summary>No image for a null or empty name, so that an optional icon can be passed on as a string.</summary>
		public static implicit operator ImageMoniker?(string? name) => string.IsNullOrEmpty(name) ? default(ImageMoniker?) : Custom(name);

		public static implicit operator string(ImageMoniker moniker) => moniker.Name;

		public bool Equals(ImageMoniker other) => string.Equals(Name, other.Name, StringComparison.Ordinal);

		public override bool Equals(object? obj) => obj is ImageMoniker other && Equals(other);

		public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

		public static bool operator ==(ImageMoniker left, ImageMoniker right) => left.Equals(right);

		public static bool operator !=(ImageMoniker left, ImageMoniker right) => !left.Equals(right);

		public override string ToString() => Name;
	}
}
