// Derived from ICSharpCode.Decompiler's PortablePdbWriter (MIT, ic#code) through SharpDbg's PortablePdbWriter2
// (MIT, Copyright (c) 2026 Matthew Parker, SharpDbg).
// Differences from the stock writer: it decompiles and writes no source. It takes the trees that AssemblyProjects' DecompiledAssembly
// wrote its files from, and names those files as the documents, so a debugger that reports a document name reports the file the IDE
// shows. It uses ICSharpCode.Decompiler's internal DebugInfo types, made accessible by the Publicize item in
// DecompiledSymbols.csproj. doc/technotes/decompiled-debugging.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.IL;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.Util;
using OpenDevelop.AssemblyProjects;
using SequencePoint = ICSharpCode.Decompiler.DebugInfo.SequencePoint;

// Krafs.Publicizer makes the DebugInfo types accessible to the compiler and generates IgnoresAccessChecksToAttribute, but it
// applies it through the SDK's generated assembly attributes, which this project switches off (GenerateAssemblyInfo=false).
// Without this line the runtime throws MethodAccessException on the first use of those internal types.
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("ICSharpCode.Decompiler")]

namespace OpenDevelop.DecompiledSymbols;

/// <summary>Add every file (from any thread), then write the PDB.</summary>
sealed class DecompiledPdbWriter
{
	readonly ConcurrentBag<PerFileResult> files = new();

	public static bool HasCodeViewDebugDirectoryEntry(PEFile file)
	{
		return file != null && file.Reader.ReadDebugDirectory().Any(entry => entry.Type == DebugDirectoryEntryType.CodeView);
	}

	/// <summary>Takes what the PDB needs from a file's tree, which is not kept.</summary>
	public void Add(DecompiledTree file)
	{
		if (!file.Tree.HasChildren)
			return;
		var sequencePoints = file.Decompiler.CreateSequencePoints(file.Tree);
		var debugInfo = new DebugInfoGenerator(file.Decompiler.TypeSystem);
		file.Tree.AcceptVisitor(debugInfo);
		files.Add(new PerFileResult(file.FileName, file.Hash, sequencePoints, debugInfo));
	}

	public void Write(PEFile file, Stream targetStream)
	{
		// The PDB must carry the id of the PE's CodeView entry, or a debugger refuses it
		var debugDir = file.Reader.ReadDebugDirectory().Cast<DebugDirectoryEntry?>().LastOrDefault(dir => dir!.Value.Type == DebugDirectoryEntryType.CodeView)
			?? throw new InvalidOperationException("The module has no CodeView entry to take the PDB's id from.");
		var pdbId = new BlobContentId(file.Reader.ReadCodeViewDebugDirectoryData(debugDir).Guid, debugDir.Stamp);

		MetadataBuilder metadata = new MetadataBuilder();
		MetadataReader reader = file.Metadata;
		var entrypointHandle = MetadataTokens.MethodDefinitionHandle(file.Reader.PEHeaders.CorHeader.EntryPointTokenOrRelativeVirtualAddress);

		var sequencePointBlobs = new Dictionary<MethodDefinitionHandle, (DocumentHandle Document, BlobHandle SequencePoints)>();
		var localScopes = new List<(MethodDefinitionHandle Method, ImportScopeInfo Import, int Offset, int Length, HashSet<ILVariable> Locals)>();
		var stateMachineMethods = new List<(MethodDefinitionHandle MoveNextMethod, MethodDefinitionHandle KickoffMethod)>();
		var customDebugInfo = new List<(EntityHandle Parent, GuidHandle Guid, BlobHandle Blob)>();
		var customMethodDebugInfo = new List<(MethodDefinitionHandle Parent, GuidHandle Guid, BlobHandle Blob)>();
		var globalImportScope = metadata.AddImportScope(default, default);

		foreach (var result in files.OrderBy(result => result.FileName, StringComparer.Ordinal))
		{
			var name = metadata.GetOrAddDocumentName(result.FileName);

			// Create Document(Handle)
			var document = metadata.AddDocument(name,
				hashAlgorithm: metadata.GetOrAddGuid(KnownGuids.HashAlgorithmSHA256),
				hash: metadata.GetOrAddBlob(result.Hash),
				language: metadata.GetOrAddGuid(KnownGuids.CSharpLanguageGuid));

			result.DebugInfoGen.GenerateImportScopes(metadata, globalImportScope);

			localScopes.AddRange(result.DebugInfoGen.LocalScopes);

			foreach (var function in result.DebugInfoGen.Functions)
			{
				var method = function.MoveNextMethod ?? function.Method ?? throw new InvalidOperationException("Function does not have a method associated with it");
				var methodHandle = (MethodDefinitionHandle)method.MetadataToken;
				result.SequencePoints.TryGetValue(function, out var points);
				ProcessMethod(methodHandle, document, points);
				if (function.MoveNextMethod != null)
				{
					stateMachineMethods.Add((
						(MethodDefinitionHandle)function.MoveNextMethod.MetadataToken,
						(MethodDefinitionHandle)function.Method.MetadataToken
					));
					customDebugInfo.Add((
						function.MoveNextMethod.MetadataToken,
						metadata.GetOrAddGuid(KnownGuids.StateMachineHoistedLocalScopes),
						metadata.GetOrAddBlob(BuildStateMachineHoistedLocalScopes(function))
					));
				}
				// Runtime-async methods (.NET 11) are IsAsync from their signature but carry no
				// state machine, so AsyncAwaitDecompiler never populates AsyncDebugInfo and its
				// Awaits stays an uninitialized ImmutableArray. They have no yield/resume offsets
				// to record, so omit stepping information entirely - matching the C# compiler,
				// which emits none either - rather than build a blob from the default struct.
				if (function.IsAsync && !function.AsyncDebugInfo.Awaits.IsDefault)
				{
					customMethodDebugInfo.Add((methodHandle,
						metadata.GetOrAddGuid(KnownGuids.MethodSteppingInformation),
						metadata.GetOrAddBlob(function.AsyncDebugInfo.BuildBlob(methodHandle))));
				}
			}

			// Sequence points are keyed by the ILFunction resolved through the IL instruction
			// tree, which still resolves for member initializers that were lifted out of a
			// constructor the decompiler omits from the output (an implicit default constructor,
			// an implicit static constructor, or a primary constructor). DebugInfoGenerator only
			// discovers functions through their declaration syntax, so those constructors are not
			// in its set; emit their sequence points here so the lifted initializers stay
			// breakpointable.
			var emittedFunctions = new HashSet<ILFunction>(result.DebugInfoGen.Functions);
			foreach (var (function, points) in result.SequencePoints)
			{
				if (!emittedFunctions.Add(function))
					continue;
				var method = function.MoveNextMethod ?? function.Method;
				if (method == null || method.MetadataToken.IsNil)
					continue;
				ProcessMethod((MethodDefinitionHandle)method.MetadataToken, document, points);
			}
		}

		foreach (var method in reader.MethodDefinitions)
		{
			var md = reader.GetMethodDefinition(method);

			if (sequencePointBlobs.TryGetValue(method, out var info))
			{
				metadata.AddMethodDebugInformation(info.Document, info.SequencePoints);
			}
			else
			{
				metadata.AddMethodDebugInformation(default, default);
			}
		}

		localScopes.Sort((x, y) => {
			if (x.Method != y.Method)
			{
				return MetadataTokens.GetRowNumber(x.Method) - MetadataTokens.GetRowNumber(y.Method);
			}
			if (x.Offset != y.Offset)
			{
				return x.Offset - y.Offset;
			}
			return y.Length - x.Length;
		});
		foreach (var localScope in localScopes)
		{
			int nextRow = metadata.GetRowCount(TableIndex.LocalVariable) + 1;
			var firstLocalVariable = MetadataTokens.LocalVariableHandle(nextRow);

			foreach (var local in localScope.Locals.OrderBy(l => l.Index))
			{
				var localVarName = local.Name != null ? metadata.GetOrAddString(local.Name) : default;
				metadata.AddLocalVariable(LocalVariableAttributes.None, local.Index.Value, localVarName);
			}

			metadata.AddLocalScope(localScope.Method, localScope.Import.Handle, firstLocalVariable,
				default, localScope.Offset, localScope.Length);
		}

		stateMachineMethods.SortBy(row => MetadataTokens.GetRowNumber(row.MoveNextMethod));
		foreach (var row in stateMachineMethods)
		{
			metadata.AddStateMachineMethod(row.MoveNextMethod, row.KickoffMethod);
		}
		customMethodDebugInfo.SortBy(row => MetadataTokens.GetRowNumber(row.Parent));
		foreach (var row in customMethodDebugInfo)
		{
			metadata.AddCustomDebugInformation(row.Parent, row.Guid, row.Blob);
		}
		customDebugInfo.SortBy(row => MetadataTokens.GetRowNumber(row.Parent));
		foreach (var row in customDebugInfo)
		{
			metadata.AddCustomDebugInformation(row.Parent, row.Guid, row.Blob);
		}

		PortablePdbBuilder serializer = new PortablePdbBuilder(metadata, GetRowCounts(reader), entrypointHandle, blobs => pdbId);
		BlobBuilder blobBuilder = new BlobBuilder();
		serializer.Serialize(blobBuilder);
		blobBuilder.WriteContentTo(targetStream);

		void ProcessMethod(MethodDefinitionHandle method, DocumentHandle document, List<SequencePoint> sequencePoints)
		{
			var methodDef = reader.GetMethodDefinition(method);
			int localSignatureRowId;
			MethodBodyBlock methodBody;
			if (methodDef.RelativeVirtualAddress != 0)
			{
				methodBody = file.Reader.GetMethodBody(methodDef.RelativeVirtualAddress);
				localSignatureRowId = methodBody.LocalSignature.IsNil ? 0 : MetadataTokens.GetRowNumber(methodBody.LocalSignature);
			}
			else
			{
				methodBody = null;
				localSignatureRowId = 0;
			}

			// Check if sequence points were already processed - ILFunction gets defined in C# twice:
			// This may happen if a compiler-generated function gets transformed into a lambda expression,
			// but its method definition is not removed from the syntax tree.
			if (!sequencePointBlobs.ContainsKey(method))
			{
				if (sequencePoints?.Count > 0)
					sequencePointBlobs.Add(method, (document, EncodeSequencePoints(metadata, localSignatureRowId, LeaveOutLoopEntryBranches(sequencePoints, methodBody))));
				else
					sequencePointBlobs.Add(method, (default, default));
			}
			else
			{
				Debug.Assert(false, "Duplicate sequence point definition detected: " + MetadataTokens.GetToken(method).ToString("X8"));
			}
		}
	}

	static BlobBuilder BuildStateMachineHoistedLocalScopes(ILFunction function)
	{
		var builder = new BlobBuilder();
		foreach (var variable in function.Variables.Where(v => v.StateMachineField != null).OrderBy(v => MetadataTokens.GetRowNumber(v.StateMachineField.MetadataToken)))
		{
			builder.WriteUInt32(0);
			builder.WriteUInt32((uint)function.CodeSize);
		}
		return builder;
	}

	/// <summary>
	/// A loop whose condition is compiled below its body is entered by a branch to that condition, and the decompiler counts the branch
	/// as part of the body's first statement. A breakpoint on that statement would then sit on the branch, which runs once, and not
	/// stop in any iteration. So the statement starts after the branch, which goes with the statement before the loop.
	/// </summary>
	static List<SequencePoint> LeaveOutLoopEntryBranches(List<SequencePoint> sequencePoints, MethodBodyBlock methodBody)
	{
		if (methodBody == null)
			return sequencePoints;
		var il = methodBody.GetILReader();
		foreach (var point in sequencePoints)
		{
			if (point.IsHidden || point.Offset >= il.Length)
				continue;
			il.Offset = point.Offset;
			var opCode = (ILOpCode)il.ReadByte();
			if (opCode is not (ILOpCode.Br or ILOpCode.Br_s))
				continue;
			int distance = opCode == ILOpCode.Br ? il.ReadInt32() : il.ReadSByte();
			// A statement that is nothing but the branch (break, continue, goto) keeps it
			if (il.Offset < point.EndOffset && il.Offset + distance >= point.EndOffset)
				point.Offset = il.Offset;
		}
		return sequencePoints;
	}

	static BlobHandle EncodeSequencePoints(MetadataBuilder metadata, int localSignatureRowId, List<SequencePoint> sequencePoints)
	{
		if (sequencePoints.Count == 0)
			return default;
		var writer = new BlobBuilder();
		// header:
		writer.WriteCompressedInteger(localSignatureRowId);

		int previousOffset = -1;
		int previousStartLine = -1;
		int previousStartColumn = -1;

		for (int i = 0; i < sequencePoints.Count; i++)
		{
			var sequencePoint = sequencePoints[i];
			// delta IL offset:
			if (i > 0)
				writer.WriteCompressedInteger(sequencePoint.Offset - previousOffset);
			else
				writer.WriteCompressedInteger(sequencePoint.Offset);
			previousOffset = sequencePoint.Offset;

			if (sequencePoint.IsHidden)
			{
				writer.WriteInt16(0);
				continue;
			}

			int lineDelta = sequencePoint.EndLine - sequencePoint.StartLine;
			int columnDelta = sequencePoint.EndColumn - sequencePoint.StartColumn;

			writer.WriteCompressedInteger(lineDelta);

			if (lineDelta == 0)
			{
				writer.WriteCompressedInteger(columnDelta);
			}
			else
			{
				writer.WriteCompressedSignedInteger(columnDelta);
			}

			if (previousStartLine < 0)
			{
				writer.WriteCompressedInteger(sequencePoint.StartLine);
				writer.WriteCompressedInteger(sequencePoint.StartColumn);
			}
			else
			{
				writer.WriteCompressedSignedInteger(sequencePoint.StartLine - previousStartLine);
				writer.WriteCompressedSignedInteger(sequencePoint.StartColumn - previousStartColumn);
			}

			previousStartLine = sequencePoint.StartLine;
			previousStartColumn = sequencePoint.StartColumn;
		}

		return metadata.GetOrAddBlob(writer);
	}

	static ImmutableArray<int> GetRowCounts(MetadataReader reader)
	{
		var builder = ImmutableArray.CreateBuilder<int>(MetadataTokens.TableCount);
		for (int i = 0; i < MetadataTokens.TableCount; i++)
		{
			builder.Add(reader.GetTableRowCount((TableIndex)i));
		}

		return builder.MoveToImmutable();
	}

	sealed record PerFileResult(string FileName, byte[] Hash, Dictionary<ILFunction, List<SequencePoint>> SequencePoints, DebugInfoGenerator DebugInfoGen);
}
