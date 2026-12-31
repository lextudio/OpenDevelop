#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ICSharpCode.SharpDevelop.Templates
{
	/// <summary>
	/// The name of the type in a new file. The item templates of the SDK write the name of the file, which does not compile
	/// for Item.Part or my-item: as in Visual Studio, these become Item (the file is another part of it) and my_item.
	/// </summary>
	static class ItemClassName
	{
		/// <summary>The name of the type for a file of this name, without its extension.</summary>
		internal static string For(string fileName)
		{
			string root = fileName.Split('.')[0];
			string name = string.Concat(root.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_'));
			return name.Length > 0 && char.IsDigit(name[0]) ? "_" + name : name;
		}

		/// <summary>Writes a valid name into the code files that a template has just created with the name of the file.</summary>
		internal static void Correct(IEnumerable<string> createdFiles, string fileName)
		{
			string name = For(fileName);
			if (name.Length == 0 || name == fileName)
				return;
			foreach (string file in createdFiles) {
				if (Path.GetExtension(file).ToLowerInvariant() is not (".cs" or ".vb" or ".fs" or ".xaml" or ".axaml" or ".cshtml") || !File.Exists(file))
					continue;
				using var reader = new StreamReader(file, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
				string text = reader.ReadToEnd();
				var encoding = reader.CurrentEncoding;
				reader.Dispose();
				string corrected = Correct(text, fileName, name);
				if (corrected != text)
					File.WriteAllText(file, corrected, encoding);
			}
		}

		/// <summary>Not in a namespace, and not where the name goes on, as in the file name Item.Part.xaml. The class of a Razor page is ItemModel.</summary>
		internal static string Correct(string text, string fileName, string name)
			=> Regex.Replace(text, @"(?<!\bnamespace\s+[\w.]*)(?<!\w)" + Regex.Escape(fileName) + @"(?!(?!Model\b)\w|[.-]\w)", name);
	}
}
