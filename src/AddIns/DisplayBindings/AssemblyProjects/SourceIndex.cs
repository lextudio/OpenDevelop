#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.TypeSystem;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>A place in a decompiled file; line and column count from 1.</summary>
	public sealed record SourcePosition(string FileName, int Line, int Column);

	/// <summary>
	/// Where the members and statements of one decompiled file are, by metadata token and IL offset. Written beside the file, so that a
	/// file of an earlier session can be navigated to without decompiling it again.
	/// </summary>
	sealed class SourceIndex
	{
		const int Magic = 0x3149534F; // "OSI1"

		readonly record struct Place(int Line, int Column);
		readonly record struct Statement(int Offset, int EndOffset, Place Place);

		readonly Dictionary<int, Place> members = new();
		readonly Dictionary<int, List<Statement>> statements = new();

		public static string FileNameFor(string sourceFile) => sourceFile + ".map";

		/// <summary>From a tree that was just written by a writer that set the locations of its nodes.</summary>
		public static SourceIndex Create(SyntaxTree tree, CSharpDecompiler decompiler)
		{
			var index = new SourceIndex();
			foreach (var declaration in tree.Descendants.OfType<EntityDeclaration>()) {
				if (declaration.GetSymbol() is not IEntity { MetadataToken.IsNil: false } entity)
					continue;
				// A field is named by its variable, an indexer or operator by nothing.
				var name = declaration.Children.OfType<VariableInitializer>().FirstOrDefault()?.NameToken ?? declaration.NameToken;
				var start = name is { StartLocation.IsEmpty: false } ? name.StartLocation : declaration.StartLocation;
				if (!start.IsEmpty)
					index.members.TryAdd(MetadataTokens.GetToken(entity.MetadataToken), new Place(start.Line, start.Column));
			}
			foreach (var (function, points) in decompiler.CreateSequencePoints(tree)) {
				// The code of an iterator or async method runs in MoveNext, which is what a stack frame names.
				if ((function.MoveNextMethod ?? function.Method) is not { MetadataToken.IsNil: false } method)
					continue;
				var list = points.Where(point => !point.IsHidden).Select(point => new Statement(point.Offset, point.EndOffset, new Place(point.StartLine, point.StartColumn))).ToList();
				if (list.Count > 0)
					index.statements.TryAdd(MetadataTokens.GetToken(method.MetadataToken), list);
			}
			return index;
		}

		/// <summary>The statement at the offset, or the last one before it; without an offset the declaration, or the method's first statement.</summary>
		public (int Line, int Column)? Find(int token, int? ilOffset)
		{
			statements.TryGetValue(token, out var list);
			if (list != null && (ilOffset != null || !members.ContainsKey(token))) {
				int offset = ilOffset ?? 0;
				var hit = list.Where(s => s.Offset <= offset && offset < s.EndOffset).Concat(list.Where(s => s.Offset <= offset).OrderByDescending(s => s.Offset))
					.Concat(list.OrderBy(s => s.Offset)).First();
				return (hit.Place.Line, hit.Place.Column);
			}
			return members.TryGetValue(token, out var place) ? (place.Line, place.Column) : null;
		}

		/// <summary>The token of the last declaration that starts at or before the place; null before the first one.</summary>
		public int? FindToken(int line, int column)
			=> members.Where(member => member.Value.Line < line || member.Value.Line == line && member.Value.Column <= column)
				.OrderByDescending(member => member.Value.Line).ThenByDescending(member => member.Value.Column).Select(member => (int?)member.Key).FirstOrDefault();

		public void Write(string path)
		{
			using var writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew));
			writer.Write(Magic);
			writer.Write7BitEncodedInt(members.Count);
			foreach (var (token, place) in members) {
				writer.Write(token);
				WritePlace(writer, place);
			}
			writer.Write7BitEncodedInt(statements.Count);
			foreach (var (token, list) in statements) {
				writer.Write(token);
				writer.Write7BitEncodedInt(list.Count);
				foreach (var statement in list) {
					writer.Write7BitEncodedInt(statement.Offset);
					writer.Write7BitEncodedInt(statement.EndOffset);
					WritePlace(writer, statement.Place);
				}
			}
		}

		/// <summary>The index, or null when the file is missing or damaged.</summary>
		public static SourceIndex? TryRead(string path)
		{
			try {
				using var reader = new BinaryReader(File.OpenRead(path));
				if (reader.ReadInt32() != Magic)
					return null;
				var index = new SourceIndex();
				for (int i = reader.Read7BitEncodedInt(); i > 0; i--)
					index.members[reader.ReadInt32()] = ReadPlace(reader);
				for (int i = reader.Read7BitEncodedInt(); i > 0; i--) {
					int token = reader.ReadInt32();
					var list = new List<Statement>();
					for (int j = reader.Read7BitEncodedInt(); j > 0; j--)
						list.Add(new Statement(reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt(), ReadPlace(reader)));
					if (list.Count > 0)
						index.statements[token] = list;
				}
				return index;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
				return null;
			}
		}

		static void WritePlace(BinaryWriter writer, Place place)
		{
			writer.Write7BitEncodedInt(place.Line);
			writer.Write7BitEncodedInt(place.Column);
		}

		static Place ReadPlace(BinaryReader reader) => new(reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt());
	}
}
