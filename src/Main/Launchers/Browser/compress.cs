// Replaces each file of a folder with a zstd one, for split-site.ps1: the .NET SDK has zstd, the .NET of an older PowerShell does not.
//
//   dotnet run compress.cs -- <folder>
using System.IO.Compression;

// Browsers refuse a window of more than 8 MB.
var options = new ZstandardCompressionOptions { Quality = 19, WindowLog2 = 23, AppendChecksum = true };
Parallel.ForEach(Directory.GetFiles(args[0]), new ParallelOptions { MaxDegreeOfParallelism = 2 }, file => {
	byte[] content = File.ReadAllBytes(file);
	using var stream = new ZstandardStream(File.Create(file), options, leaveOpen: false);
	stream.SetSourceLength(content.Length);
	stream.Write(content);
});
