using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Android.OS;

namespace OpenDevelop.Launchers.Android;

/// <summary>
/// The IDE's files, which build.sh puts into the package as one archive. The IDE needs them as files, so the first start of each version
/// unpacks them into <see cref="IdeFiles.Folder"/>. Nothing of the user's is in there.
/// </summary>
static class PackedFiles
{
	const string Archive = "files.tgz", Description = "files.txt";
	const long Reserve = 100_000_000;

	static readonly Lazy<(string Id, long Size)> packed = new(() => {
		using var reader = new StreamReader(global::Android.App.Application.Context.Assets!.Open(Description));
		return (reader.ReadLine()!, long.Parse(reader.ReadLine()!));
	});
	static Task? running;

	/// <summary>Written last: without it, or with another archive's name in it, the folder is not complete.</summary>
	static string Stamp => Path.Combine(IdeFiles.Folder, "stamp");

	public static bool AreUnpacked => File.Exists(Stamp) && File.ReadAllText(Stamp) == packed.Value.Id;

	/// <summary>0 to 100.</summary>
	public static int Progress { get; private set; }

	/// <summary>Unpacks them on another thread, or answers with the work that is going on already. Call it on the main thread.</summary>
	public static Task UnpackAsync()
	{
		if (running is null or { IsFaulted: true })
			running = Task.Run(Unpack);
		return running;
	}

	static void Unpack()
	{
		Progress = 0;
		// Another version's files are of no use to this package, and there may not be room for both.
		if (Directory.Exists(IdeFiles.Folder)) {
			File.Delete(Stamp);
			Directory.Delete(IdeFiles.Folder, recursive: true);
		}
		Directory.CreateDirectory(IdeFiles.Folder);

		long size = packed.Value.Size, free = new StatFs(IdeFiles.Folder).AvailableBytes, needed = size + Reserve;
		if (free < needed)
			throw new IOException($"OpenDevelop needs {needed / 1_000_000} MB of free storage for its files, but only {free / 1_000_000} MB are free. Make some room and try again.");

		using var archive = global::Android.App.Application.Context.Assets!.Open(Archive);
		using var reader = new TarReader(new GZipStream(archive, CompressionMode.Decompress));
		long done = 0;
		while (reader.GetNextEntry() is { } entry) {
			string path = Path.Combine(IdeFiles.Folder, entry.Name);
			if (entry.EntryType == TarEntryType.Directory) {
				Directory.CreateDirectory(path);
			} else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile) {
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				using (var file = File.Create(path))
					entry.DataStream?.CopyTo(file);
				done += entry.Length;
				Progress = (int)Math.Min(100, done * 100 / size);
			}
		}
		// A device that loses power must not keep the stamp and lose the files.
		sync();
		File.WriteAllText(Stamp, packed.Value.Id);
	}

	[DllImport("libc")]
	static extern void sync();
}
