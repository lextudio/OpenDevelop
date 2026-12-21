using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace OpenDevelop.Base.Tests;

/// <summary>Makes a portable PDB for an existing assembly, with the id the assembly names: every method is on one line of one source file.</summary>
static class SyntheticPdb
{
	static readonly Guid SourceLinkKind = new("CC110556-A091-4D38-9FEC-25AB9A351A6A");
	static readonly Guid CSharp = new("3F5162F8-07C6-11D3-9053-00C04FA302A1");

	/// <summary>The PDB and the path a symbol server has it under.</summary>
	public static (byte[] Pdb, string ServerPath) Create(string assembly, string document, int line, string sourceLinkJson, bool wrongId = false)
	{
		using var pe = new PEReader(File.OpenRead(assembly));
		var reader = pe.GetMetadataReader();
		var codeView = pe.ReadDebugDirectory().Single(e => e.IsPortableCodeView);
		var data = pe.ReadCodeViewDebugDirectoryData(codeView);
		string name = Path.GetFileName(data.Path.Replace('\\', '/')).ToLowerInvariant();

		var metadata = new MetadataBuilder();
		var file = metadata.AddDocument(metadata.GetOrAddDocumentName(document), default, default, metadata.GetOrAddGuid(CSharp));
		var points = new BlobBuilder();
		points.WriteCompressedInteger(0); // no local signature
		points.WriteCompressedInteger(0); // IL offset 0
		points.WriteCompressedInteger(0); // on one line
		points.WriteCompressedInteger(5); // five columns
		points.WriteCompressedInteger(line);
		points.WriteCompressedInteger(1);
		var blob = metadata.GetOrAddBlob(points);
		for (int i = 0; i < reader.GetTableRowCount(TableIndex.MethodDef); i++)
			metadata.AddMethodDebugInformation(file, blob);
		metadata.AddCustomDebugInformation(EntityHandle.ModuleDefinition, metadata.GetOrAddGuid(SourceLinkKind), metadata.GetOrAddBlob(Encoding.UTF8.GetBytes(sourceLinkJson)));

		var rows = Enumerable.Range(0, MetadataTokens.TableCount).Select(i => i < (int)TableIndex.Document ? reader.GetTableRowCount((TableIndex)i) : 0);
		var id = new BlobContentId(wrongId ? Guid.NewGuid() : data.Guid, codeView.Stamp);
		var result = new BlobBuilder();
		new PortablePdbBuilder(metadata, [.. rows], default, _ => id).Serialize(result);
		return (result.ToArray(), $"{name}/{data.Guid:N}ffffffff/{name}");
	}
}
