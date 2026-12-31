using System;
using System.IO;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// The arrangements that applying a saved layout or "Documents only" replaced, one file per <see cref="LayoutConfiguration"/>.
	/// Choosing the layout in use again brings its arrangement back.
	/// </summary>
	sealed class ReplacedArrangements(string directory)
	{
		/// <summary>Keeps the arrangement of now, unless one is kept already: that is the user's own, this one was applied over it.</summary>
		/// <param name="write">Writes the arrangement into the file it is given.</param>
		public void Keep(string layoutFileName, Action<string> write)
		{
			string path = Path.Combine(directory, layoutFileName);
			if (File.Exists(path))
				return;
			Directory.CreateDirectory(directory);
			write(path);
		}

		/// <summary>The file with the kept arrangement; null when there is none.</summary>
		public string Find(string layoutFileName)
		{
			string path = Path.Combine(directory, layoutFileName);
			return File.Exists(path) ? path : null;
		}

		public void Forget(string layoutFileName)
		{
			if (Find(layoutFileName) is { } path)
				File.Delete(path);
		}
	}
}
