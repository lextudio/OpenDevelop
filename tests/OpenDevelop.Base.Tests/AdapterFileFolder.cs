namespace OpenDevelop.Base.Tests;

/// <summary>A folder with an empty SharpDbg.Cli.dll where a debug session looks for one. For tests that never run it: CI has none
/// beside the test program, and a developer's machine only when the sharpdbg checkout next to this repository is built.</summary>
sealed class AdapterFileFolder : IDisposable
{
	readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("od-adapter-");

	public AdapterFileFolder()
	{
		var bin = folder.CreateSubdirectory(System.IO.Path.Combine("artifacts", "bin", "SharpDbg.Cli", "debug"));
		File.WriteAllBytes(System.IO.Path.Combine(bin.FullName, "SharpDbg.Cli.dll"), []);
	}

	/// <summary>What DapSession takes as the way from the repository to that folder.</summary>
	public string[] Path => [folder.FullName];

	public void Dispose() => folder.Delete(recursive: true);
}
