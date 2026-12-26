using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What a program shows its windows with, if it has any.</summary>
enum ProgramWindows
{
	None,
	Wpf,
	/// <summary>Maybe beside WPF: a project with OpenAvalon.Sdk has both unless it sets UseWPF to false.</summary>
	WindowsForms,
}

static class ProgramWindowsReader
{
	/// <summary>Goes by the assemblies that the program refers to. A file that is no assembly has no windows; its start says what is wrong.</summary>
	public static ProgramWindows Read(string file)
	{
		try {
			using var image = new PEReader(File.OpenRead(file));
			MetadataReader metadata = image.GetMetadataReader();
			HashSet<string> references = [.. metadata.AssemblyReferences.Select(reference => metadata.GetString(metadata.GetAssemblyReference(reference).Name))];
			return references.Contains("System.Windows.Forms") ? ProgramWindows.WindowsForms
				: references.Contains("PresentationFramework") ? ProgramWindows.Wpf
				: ProgramWindows.None;
		} catch (Exception e) when (e is IOException or BadImageFormatException or InvalidOperationException) {
			return ProgramWindows.None;
		}
	}
}
