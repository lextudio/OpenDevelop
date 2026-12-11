using System;
using System.IO;
using System.Linq;

using ICSharpCode.Core;

namespace SearchAndReplace
{
	/// <summary>
	/// The "File types" of Find in Files: file name patterns separated by semicolons, such as "*.cs;*.xaml".
	/// </summary>
	public sealed class FileTypeFilter
	{
		readonly string patterns;

		public FileTypeFilter(string filter)
		{
			var parts = (filter ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			// "*.*" is the default and means every file, also one without an extension.
			if (parts.Length > 0 && !parts.Contains("*.*") && !parts.Contains("*"))
				patterns = string.Join(";", parts);
		}

		public bool Matches(string fileName)
		{
			return patterns == null || fileName != null && FileUtility.MatchesPattern(Path.GetFileName(fileName), patterns);
		}
	}
}
