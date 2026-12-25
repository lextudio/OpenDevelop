#nullable enable
using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.Util;
using ICSharpCode.ILSpy;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The IL of a type or member, as a file in the assembly's folder: it opens, and is marked, like the C# files there. The folder IL is not
	/// among the project's files, so nothing lists or loads what is in it.
	/// </summary>
	public static class IlCode
	{
		/// <summary>Writes the file unless it is there, and returns its path. Null when the token names no type or member of the assembly.</summary>
		/// <param name="withCSharp">With the C# code of the instructions in comments, in a file of its own.</param>
		public static Task<string?> EnsureFileAsync(DecompiledAssembly assembly, int metadataToken, bool withCSharp = false, CancellationToken cancellationToken = default) => Task.Run(async () => {
			var handle = MetadataTokens.EntityHandle(metadataToken);
			if (assembly.Read(module => NameOf(module.Metadata, handle)) is not { } name)
				return null;
			// A folder for each token, as members share names; the file keeps the member's name for its tab.
			string file = Path.ChangeExtension(SafePaths.FileName(PathUtilities.CleanUpFileName(name.TrimStart('.'), ".cs"), name), withCSharp ? ".CSharp.il" : ".il");
			string path = Path.Combine(assembly.Folder, "IL", metadataToken.ToString("x8"), file);
			SafePaths.DemandInside(assembly.Folder, path);
			if (File.Exists(path))
				return path;
			var types = withCSharp ? await assembly.GetTypeSystemAsync().ConfigureAwait(false) : null;
			var output = new PlainTextOutput();
			MethodBodyDisassembler body = types == null ? new MethodBodyDisassembler(output, cancellationToken)
				: new CSharpILMixedLanguage.MixedMethodBodyDisassembler(output, assembly.Settings, _ => assembly.CreateDecompiler(types, cancellationToken), cancellationToken);
			body.DetectControlStructure = true;
			string text = FileHeader.AsText(assembly.Header) + assembly.Read(module => Disassemble(module, handle, assembly.Resolver, output, body, cancellationToken));
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try {
				File.WriteAllText(temporary, text, Encoding.UTF8);
				File.SetAttributes(temporary, FileAttributes.ReadOnly);
				try {
					File.Move(temporary, path);
				} catch (IOException) when (File.Exists(path)) {
					// Another OpenDevelop wrote the same text first.
				}
			} finally {
				DecompiledCache.DeleteFile(temporary);
			}
			return path;
		}, cancellationToken);

		static string? NameOf(MetadataReader metadata, EntityHandle handle)
		{
			if (handle.IsNil || !MetadataTokens.TryGetTableIndex(handle.Kind, out var table) || MetadataTokens.GetRowNumber(handle) > metadata.GetTableRowCount(table))
				return null;
			StringHandle name = handle.Kind switch {
				HandleKind.TypeDefinition => metadata.GetTypeDefinition((TypeDefinitionHandle)handle).Name,
				HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)handle).Name,
				HandleKind.FieldDefinition => metadata.GetFieldDefinition((FieldDefinitionHandle)handle).Name,
				HandleKind.PropertyDefinition => metadata.GetPropertyDefinition((PropertyDefinitionHandle)handle).Name,
				HandleKind.EventDefinition => metadata.GetEventDefinition((EventDefinitionHandle)handle).Name,
				_ => default,
			};
			return name.IsNil ? null : metadata.GetString(name);
		}

		static string Disassemble(PEFile module, EntityHandle handle, IAssemblyResolver resolver, PlainTextOutput output, MethodBodyDisassembler body, CancellationToken cancellationToken)
		{
			var disassembler = new ReflectionDisassembler(output, body, cancellationToken) { AssemblyResolver = resolver };
			switch (handle.Kind) {
				case HandleKind.TypeDefinition:
					disassembler.DisassembleType(module, (TypeDefinitionHandle)handle);
					break;
				case HandleKind.MethodDefinition:
					disassembler.DisassembleMethod(module, (MethodDefinitionHandle)handle);
					break;
				case HandleKind.FieldDefinition:
					disassembler.DisassembleField(module, (FieldDefinitionHandle)handle);
					break;
				case HandleKind.PropertyDefinition: {
					// The property itself has no code: its accessors do.
					var property = (PropertyDefinitionHandle)handle;
					disassembler.DisassembleProperty(module, property);
					var accessors = module.Metadata.GetPropertyDefinition(property).GetAccessors();
					Accessors(accessors.Getter, accessors.Setter);
					break;
				}
				case HandleKind.EventDefinition: {
					var definition = (EventDefinitionHandle)handle;
					disassembler.DisassembleEvent(module, definition);
					var accessors = module.Metadata.GetEventDefinition(definition).GetAccessors();
					Accessors(accessors.Adder, accessors.Remover, accessors.Raiser);
					break;
				}
			}
			return output.ToString();

			void Accessors(params MethodDefinitionHandle[] methods)
			{
				foreach (var method in methods) {
					if (method.IsNil)
						continue;
					output.WriteLine();
					disassembler.DisassembleMethod(module, method);
				}
			}
		}
	}
}
