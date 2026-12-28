using System;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The files with the texts of the IDE and its add-ins. The English ones are in the sources; those of the other languages are
/// written by the build from the XLIFF files, below translations/obj/culture in the folder of their English file.
/// </summary>
static class TranslatedFiles
{
	const string Ide = "data/resources", FileName = "string-resources.json";

	/// <summary>A file of the IDE's own texts, such as StringResources.resx or StringResources.de.resx.</summary>
	public static string OfTheIde(string fileName)
		=> fileName == "StringResources.resx" ? Path.Combine(ProductCopyrightTests.RepositoryRoot(), Ide, fileName) : Existing(Path.Combine(Folder(Ide), fileName));

	/// <summary>The files of the IDE's own texts in the other languages.</summary>
	public static string[] OfTheIde()
	{
		string[] files = Directory.GetFiles(Folder(Ide), "StringResources.*.resx").Order(StringComparer.Ordinal).ToArray();
		Assert.True(files.Length > 0, "The build wrote no translations of the IDE.");
		return files;
	}

	/// <summary>The texts that an add-in brings itself; no language is English.</summary>
	/// <param name="project">The folder of the add-in's project, from the root of the repository.</param>
	public static string OfAddIn(string project, string language)
		=> language == "" ? Path.Combine(ProductCopyrightTests.RepositoryRoot(), project, ".vsextension", FileName) : Existing(Path.Combine(Folder(project + "/.vsextension"), language, FileName));

	/// <summary>The folder with the generated files for an English file of this folder.</summary>
	public static string Folder(string folder)
	{
		string path = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "translations", "obj", "culture", folder);
		Assert.True(Directory.Exists(path), path + " is missing: the build writes the translations there (translations/OpenDevelop.CultureFiles.targets).");
		return path;
	}

	static string Existing(string path)
	{
		Assert.True(File.Exists(path), path + " is missing: the build did not write this translation.");
		return path;
	}
}

public sealed class TranslatedFilesTests
{
	/// <summary>The tests that read translations must not pass when the build has not written them.</summary>
	[Fact]
	public void MissingTranslations_AreAFailure()
	{
		Assert.Contains("is missing", Assert.ThrowsAny<Exception>(() => TranslatedFiles.Folder("no/such/folder")).Message);
		Assert.Contains("is missing", Assert.ThrowsAny<Exception>(() => TranslatedFiles.OfTheIde("StringResources.xx.resx")).Message);
	}
}
