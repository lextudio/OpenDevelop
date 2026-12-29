using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// The start of a Windows Forms program that OpenAvalon.Sdk links into each executable: its module initializer registers the
/// platform of the process. In the design host the platform is there already, so it throws, and no type of a project that is an
/// executable could be created, such as the base form of a derived form.
/// </summary>
static class ProgramStartup
{
	const string Namespace = "OpenAvalon.Sdk", Bootstrap = "OpenAvalonWinFormsBootstrap", Initialize = "Initialize";

	/// <summary>Takes the call of that start out of the module initializer in the bytes of an assembly; the file and all other initializers stay as they are.</summary>
	/// <returns>Whether there was one.</returns>
	public static bool Remove(byte[] assembly)
	{
		using var pe = new PEReader(new MemoryStream(assembly, writable: false));
		if (!pe.HasMetadata)
			return false;
		var metadata = pe.GetMetadataReader();
		int token = 0;
		foreach (var handle in metadata.TypeDefinitions) {
			var type = metadata.GetTypeDefinition(handle);
			if (metadata.StringComparer.Equals(type.Name, Bootstrap) && metadata.StringComparer.Equals(type.Namespace, Namespace))
				token = type.GetMethods().Where(method => metadata.StringComparer.Equals(metadata.GetMethodDefinition(method).Name, Initialize))
					.Select(method => MetadataTokens.GetToken(method)).FirstOrDefault();
		}
		if (token == 0)
			return false;
		// The type <Module> is always the first one. Its static constructor is a list of calls, one for each initializer.
		var start = metadata.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(1)).GetMethods().Select(metadata.GetMethodDefinition)
			.FirstOrDefault(method => metadata.StringComparer.Equals(method.Name, ".cctor"));
		if (start.RelativeVirtualAddress == 0)
			return false;
		var body = pe.GetMethodBody(start.RelativeVirtualAddress);
		var code = body.GetILBytes()!;
		int section = pe.PEHeaders.GetContainingSectionIndex(start.RelativeVirtualAddress);
		var header = pe.PEHeaders.SectionHeaders[section];
		int offset = start.RelativeVirtualAddress - header.VirtualAddress + header.PointerToRawData;
		int codeOffset = offset + ((assembly[offset] & 3) == 2 ? 1 : 12); // the header of a tiny or a fat method
		for (int i = 0; i + 5 <= code.Length; i++) {
			if (code[i] == (byte)ILOpCode.Call && BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(i + 1)) == token) {
				assembly.AsSpan(codeOffset + i, 5).Fill((byte)ILOpCode.Nop);
				return true;
			}
		}
		return false;
	}
}
