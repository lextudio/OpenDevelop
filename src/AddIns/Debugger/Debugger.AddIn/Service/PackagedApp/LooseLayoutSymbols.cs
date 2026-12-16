using System;
using System.IO;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.PackagedApp
{
	/// <summary>
	/// Puts the PDBs next to the assemblies of a loose-layout package folder.
	///
	/// <c>winapp run</c> registers the build output as a development package and stages it in an <c>AppX</c> folder
	/// next to it (<c>bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\AppX</c>). The staged folder has the assemblies
	/// but not their PDBs, and the debugger runs the module from there, so a packaged app's user code reported
	/// "Cannot find or open the PDB file." and its breakpoints never bound. The adapter does not ask the IDE for symbols
	/// of such a module (it sends no symbolsNeeded), so the PDBs have to be where it looks: beside the assembly.
	/// </summary>
	public static class LooseLayoutSymbols
	{
		/// <summary>
		/// Copies every PDB of the build output <paramref name="buildOutput"/> that belongs to an assembly in
		/// <paramref name="layoutFolder"/> and is not there yet. A newer PDB replaces an older one. Returns the number copied;
		/// a file that cannot be copied (in use) is skipped, since the app is already running from this folder.
		/// </summary>
		public static int StagePdbs(string buildOutput, string layoutFolder)
		{
			if (string.IsNullOrEmpty(buildOutput) || string.IsNullOrEmpty(layoutFolder)
				|| !Directory.Exists(buildOutput) || !Directory.Exists(layoutFolder))
				return 0;
			int copied = 0;
			foreach (string pdb in Directory.EnumerateFiles(buildOutput, "*.pdb", SearchOption.TopDirectoryOnly)) {
				string name = Path.GetFileNameWithoutExtension(pdb);
				bool hasAssembly = File.Exists(Path.Combine(layoutFolder, name + ".dll"))
					|| File.Exists(Path.Combine(layoutFolder, name + ".exe"));
				if (!hasAssembly)
					continue;
				string target = Path.Combine(layoutFolder, name + ".pdb");
				try {
					if (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(pdb))
						continue;
					File.Copy(pdb, target, overwrite: true);
					copied++;
				} catch (IOException) {
					// in use: the layout already has a PDB the running app holds
				} catch (UnauthorizedAccessException) {
				}
			}
			return copied;
		}

		/// <summary>The staged folder winapp creates beside the build output, or null when there is none.</summary>
		public static string GetLayoutFolder(string buildOutput)
		{
			if (string.IsNullOrEmpty(buildOutput))
				return null;
			string folder = Path.Combine(buildOutput, "AppX");
			return Directory.Exists(folder) ? folder : null;
		}
	}
}
