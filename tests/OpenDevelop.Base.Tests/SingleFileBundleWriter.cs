using System.Collections.Generic;
using System.IO;

/// <summary>Writes a program with its files inside, as far as a reader of them needs it. It cannot run.</summary>
static class SingleFileBundleWriter
{
	/// <summary>As the .NET SDK writes it since .NET 6: the files, a header that lists them, and in the program the place of the header before a fixed signature.</summary>
	public static void Write(string fileName, params (byte[] Content, byte Type, string Path)[] files)
	{
		using var writer = new BinaryWriter(File.Create(fileName));
		writer.Write(new byte[64]);
		long place = writer.BaseStream.Position;
		writer.Write(0L);
		writer.Write(System.Security.Cryptography.SHA256.HashData(".net core bundle\n"u8));
		var offsets = new List<long>();
		foreach (var file in files) {
			offsets.Add(writer.BaseStream.Position);
			writer.Write(file.Content);
		}
		long header = writer.BaseStream.Position;
		writer.Write(6u);
		writer.Write(0u);
		writer.Write(files.Length);
		writer.Write("test");
		for (int i = 0; i < 5; i++) // the places of the .deps.json and .runtimeconfig.json files, and flags
			writer.Write(0L);
		for (int i = 0; i < files.Length; i++) {
			writer.Write(offsets[i]);
			writer.Write((long)files[i].Content.Length);
			writer.Write(0L); // not compressed
			writer.Write(files[i].Type);
			writer.Write(files[i].Path);
		}
		writer.BaseStream.Position = place;
		writer.Write(header);
	}
}
