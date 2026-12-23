using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace System.Diagnostics;

/// <summary>
/// The version of a file, which a browser's .NET refuses to read. MSBuild compares its own with what an SDK accepts. It comes from
/// the attributes of an assembly; another file has none, as on a desktop.
/// </summary>
public sealed class FileVersionInfo
{
	readonly Dictionary<string, string> attributes = new();

	FileVersionInfo(string fileName)
	{
		FileName = fileName;
		using var file = File.OpenRead(fileName);
		try {
			ReadAttributes(file);
		} catch (BadImageFormatException) {
			// not an assembly
		}
	}

	public static FileVersionInfo GetVersionInfo(string fileName)
	{
		ArgumentNullException.ThrowIfNull(fileName);
		string path = Path.GetFullPath(fileName);
		return File.Exists(path) ? new(path) : throw new FileNotFoundException(null, path);
	}

	public string FileName { get; }
	public string? FileVersion => Get("AssemblyFileVersionAttribute");
	public string? ProductVersion => attributes.GetValueOrDefault("AssemblyInformationalVersionAttribute") ?? FileVersion;
	public string? ProductName => Get("AssemblyProductAttribute");
	public string? CompanyName => Get("AssemblyCompanyAttribute");
	public string? FileDescription => Get("AssemblyTitleAttribute");
	public string? Comments => Get("AssemblyDescriptionAttribute");
	public string? LegalCopyright => Get("AssemblyCopyrightAttribute");
	public string? LegalTrademarks => Get("AssemblyTrademarkAttribute");
	public string? InternalName => OriginalFilename;
	public string? OriginalFilename => attributes.Count == 0 ? null : Path.GetFileName(FileName);
	public string? Language => attributes.Count == 0 ? null : "Language Neutral";
	public string? PrivateBuild => None;
	public string? SpecialBuild => None;

	public int FileMajorPart => Part(FileVersion, 0);
	public int FileMinorPart => Part(FileVersion, 1);
	public int FileBuildPart => Part(FileVersion, 2);
	public int FilePrivatePart => Part(FileVersion, 3);
	public int ProductMajorPart => Part(ProductVersion, 0);
	public int ProductMinorPart => Part(ProductVersion, 1);
	public int ProductBuildPart => Part(ProductVersion, 2);
	public int ProductPrivatePart => Part(ProductVersion, 3);

	public bool IsDebug => false;
	public bool IsPatched => false;
	public bool IsPrivateBuild => false;
	public bool IsPreRelease => false;
	public bool IsSpecialBuild => false;

	public override string ToString() => $"File: {FileName}\nFileVersion: {FileVersion}\nProductVersion: {ProductVersion}\n";

	/// <summary>null for a file that is not an assembly.</summary>
	string? None => attributes.Count == 0 ? null : "";

	string? Get(string attribute) => attributes.GetValueOrDefault(attribute) ?? None;

	/// <summary>One number of "11.0.1-preview.2+abc": the suffix belongs to none.</summary>
	static int Part(string? version, int index)
	{
		string[] parts = (version ?? "").Split('-', '+')[0].Split('.');
		return index < parts.Length && ushort.TryParse(parts[index], out ushort number) ? number : 0;
	}

	void ReadAttributes(Stream file)
	{
		using var image = new PEReader(file);
		if (!image.HasMetadata)
			return;
		var metadata = image.GetMetadataReader();
		if (!metadata.IsAssembly)
			return;
		foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes()) {
			var attribute = metadata.GetCustomAttribute(handle);
			if (attribute.Constructor.Kind != HandleKind.MemberReference)
				continue;
			var parent = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
			if (parent.Kind != HandleKind.TypeReference)
				continue;
			var type = metadata.GetTypeReference((TypeReferenceHandle)parent);
			string name = metadata.GetString(type.Name);
			if (metadata.GetString(type.Namespace) != "System.Reflection" || !IsText(name))
				continue;
			var value = metadata.GetBlobReader(attribute.Value);
			value.ReadUInt16(); // the prolog
			if (value.ReadSerializedString() is { } text)
				attributes[name] = text;
		}
	}

	/// <summary>The attributes with one string argument that a property above shows.</summary>
	static bool IsText(string attribute) => attribute is "AssemblyFileVersionAttribute" or "AssemblyInformationalVersionAttribute" or "AssemblyProductAttribute"
		or "AssemblyCompanyAttribute" or "AssemblyTitleAttribute" or "AssemblyDescriptionAttribute" or "AssemblyCopyrightAttribute" or "AssemblyTrademarkAttribute";
}
