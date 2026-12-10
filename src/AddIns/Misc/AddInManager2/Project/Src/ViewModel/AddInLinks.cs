using System;
using System.IO;
using System.Linq;

namespace ICSharpCode.AddInManager2.ViewModel
{
	/// <summary>
	/// Turns what an add-in's manifest says about itself into links and pictures. A package is shown before the user has
	/// decided to install it, so only web addresses and, inside its own folder, files of kinds that cannot run are used;
	/// anything else counts as not given.
	/// </summary>
	static class AddInLinks
	{
		static readonly string[] documents = { ".txt", ".md", ".rtf", ".html", ".htm", ".pdf" };
		static readonly string[] pictures = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico" };

		/// <summary>An http or https address, or null.</summary>
		public static Uri Web(string text)
		{
			return Uri.TryCreate(text, UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
		}

		/// <summary>An http or https address, or an existing document in <paramref name="folder"/>; null for anything else.</summary>
		public static Uri Document(string text, string folder)
		{
			return Web(text) ?? Packaged(text, folder, documents);
		}

		/// <summary>An existing picture in <paramref name="folder"/>, or null.</summary>
		public static Uri Picture(string text, string folder)
		{
			return Packaged(text, folder, pictures);
		}

		static Uri Packaged(string text, string folder, string[] extensions)
		{
			if (String.IsNullOrWhiteSpace(text) || String.IsNullOrEmpty(folder) || Path.IsPathRooted(text))
				return null;
			try
			{
				string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
				string file = Path.GetFullPath(Path.Combine(root, text.Replace('\\', '/')));
				return file.StartsWith(root, StringComparison.Ordinal)
					&& extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
					&& File.Exists(file) ? new Uri(file) : null;
			}
			catch (ArgumentException)
			{
				return null; // characters no path can have
			}
		}
	}
}
