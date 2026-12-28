using System;
using System.IO;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>The <c>.od</c> folder beside a solution, which holds what the IDE can compute again.</summary>
	public static class SolutionCacheFolder
	{
		/// <summary>
		/// Creates the folder of <paramref name="file"/>, a file somewhere below <c>.od</c>. Git ignores <c>.od</c> through a file of
		/// its own there, so the user's repository needs no line for it; one that is there stays as it is.
		/// </summary>
		public static void CreateFor(string file)
		{
			string directory = Path.GetDirectoryName(file);
			Directory.CreateDirectory(directory);
			while (directory != null && Path.GetFileName(directory) != ".od")
				directory = Path.GetDirectoryName(directory);
			if (directory == null)
				return;
			string ignore = Path.Combine(directory, ".gitignore");
			if (!File.Exists(ignore))
				File.WriteAllText(ignore, "*\n");
		}
	}
}
