using System.IO.Compression;
using System.Text;
using ICSharpCode.Decompiler;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpyX;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Extracted files are named by the package they come from, which somebody opened to look at.
/// doc/technotes/ilspy-upstream-tracking.md.
/// </summary>
public sealed class ILSpyPackageExtractionTests : IDisposable
{
	readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "od-ilspy-export-" + Guid.NewGuid().ToString("N"))).FullName;

	public void Dispose() => Directory.Delete(directory, true);

	[Fact]
	public void ExtractedEntries_CannotActAsAGitRepositoryOrABuildFile()
	{
		var entries = Entries(("HEAD", "ref: refs/heads/main"), ("config", "[core]"), ("lib/Directory.Build.props", "<Project />"),
			("lib/net11.0/My.Library.dll", "library"));

		ExtractPackageEntryContextMenuEntry.Extract(new PlainTextOutput(), entries, directory, isFile: false);

		Assert.False(File.Exists(Path.Combine(directory, "HEAD")));
		Assert.False(File.Exists(Path.Combine(directory, "lib", "Directory.Build.props")));
		Assert.Equal("library", File.ReadAllText(Path.Combine(directory, "lib", "net11.0", "My.Library.dll")));
		Assert.Equal(4, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length);
	}

	[Fact]
	public void EntriesWithTheSameName_AreAllExtracted()
	{
		var entries = Entries(("a/readme.txt", "first"), ("b/readme.txt", "second")).Select(e => (e.Entry, "readme.txt"));

		ExtractPackageEntryContextMenuEntry.Extract(new PlainTextOutput(), entries, directory, isFile: false);

		Assert.Equal(["first", "second"], Directory.GetFiles(directory).Select(File.ReadAllText).Order());
	}

	[Fact]
	public void ASingleEntry_BecomesTheChosenFile()
	{
		var target = Path.Combine(directory, "chosen.dll");
		File.WriteAllText(target, "a longer text that was there before");

		ExtractPackageEntryContextMenuEntry.Extract(new PlainTextOutput(), Entries(("lib/My.Library.dll", "library")), target, isFile: true);

		Assert.Equal("library", File.ReadAllText(target));
	}

	List<(PackageEntry Entry, string TargetFileName)> Entries(params (string Name, string Text)[] files)
	{
		var package = Path.Combine(Path.GetTempPath(), "od-ilspy-package-" + Guid.NewGuid().ToString("N") + ".nupkg");
		try {
			using (var archive = ZipFile.Open(package, ZipArchiveMode.Create)) {
				foreach (var (name, text) in files) {
					using var stream = archive.CreateEntry(name).Open();
					stream.Write(Encoding.UTF8.GetBytes(text));
				}
			}
			// The entries are read while the package is still there
			return LoadedPackage.FromZipFile(package).Entries.Select(e => ((PackageEntry)new EntryInMemory(e), e.FullName)).ToList();
		} finally {
			File.Delete(package);
		}
	}

	sealed class EntryInMemory(PackageEntry entry) : PackageEntry
	{
		readonly byte[] content = Read(entry);

		public override string Name { get; } = entry.Name;
		public override string FullName { get; } = entry.FullName;
		public override string PackageQualifiedFileName { get; } = entry.PackageQualifiedFileName;
		public override Stream TryOpenStream() => new MemoryStream(content);
		public override long? TryGetLength() => content.Length;

		static byte[] Read(PackageEntry entry)
		{
			using var stream = entry.TryOpenStream()!;
			using var copy = new MemoryStream();
			stream.CopyTo(copy);
			return copy.ToArray();
		}
	}
}
