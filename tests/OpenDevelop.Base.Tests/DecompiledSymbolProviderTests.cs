extern alias Symbols;

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.AssemblyProjects;
using Symbols::OpenDevelop.DecompiledSymbols;
using Xunit;
using SymbolChoices = Symbols::OpenDevelop.AssemblyProjects.DecompilerChoices;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// doc/technotes/decompiled-debugging.md: the PDB for a module without symbols names the files that the IDE shows for the assembly, so a
/// debugger that reports a document name reports a real, matching file.
/// </summary>
public sealed class DecompiledSymbolProviderTests : IDisposable
{
	readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "od-decompiled-symbols-" + Guid.NewGuid().ToString("N"));
	static readonly string LinqPath = typeof(System.Linq.Enumerable).Assembly.Location;
	SymbolChoices choices = SymbolChoices.Default;

	DecompiledSymbolProvider NewProvider() => new(cacheRoot, () => choices);

	public void Dispose()
	{
		if (!Directory.Exists(cacheRoot))
			return;
		foreach (var path in Directory.EnumerateFiles(cacheRoot, "*", SearchOption.AllDirectories))
			File.SetAttributes(path, FileAttributes.Normal);
		Directory.Delete(cacheRoot, true);
	}

	static Guid ReadMvid(string assemblyPath)
	{
		using var peReader = new PEReader(File.OpenRead(assemblyPath));
		var reader = peReader.GetMetadataReader();
		return reader.GetGuid(reader.GetModuleDefinition().Mvid);
	}

	static List<(string Name, byte[] Hash)> ReadDocuments(string pdbPath)
	{
		using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(pdbPath));
		var pdb = provider.GetMetadataReader();
		return pdb.Documents.Select(pdb.GetDocument).Select(document => (pdb.GetString(document.Name), pdb.GetBlobBytes(document.Hash))).ToList();
	}

	[Fact]
	public async Task ThePdbNamesTheFilesTheIdeShows()
	{
		// Some files are there already, the others are written with the symbols.
		using var shown = new DecompiledAssembly(LinqPath, new DecompiledCache(cacheRoot));
		string enumerable = await shown.EnsureFileAsync(Assert.Single(shown.Files, file => file.TypeNames.Contains("Enumerable")), TestContext.Current.CancellationToken);
		var written = File.GetLastWriteTimeUtc(enumerable);

		var pdbPath = await NewProvider().GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), null, TestContext.Current.CancellationToken);

		Assert.Equal(shown.Folder, Path.GetDirectoryName(pdbPath));
		var documents = ReadDocuments(pdbPath!);
		Assert.Contains(documents, document => document.Name == enumerable);
		Assert.Equal(written, File.GetLastWriteTimeUtc(enumerable));
		Assert.Subset(shown.Files.Select(shown.FullPath).ToHashSet(), documents.Select(document => document.Name).ToHashSet());
		// The debugger checks the file against the PDB: the hash is of exactly these bytes
		Assert.All(documents, document => Assert.Equal(SHA256.HashData(File.ReadAllBytes(document.Name)), document.Hash));
		Assert.Empty(Directory.GetFiles(cacheRoot, "*.tmp", SearchOption.AllDirectories));
	}

	[Fact]
	public async Task AStatementIsWhereTheFileHasIt()
	{
		using var shown = new DecompiledAssembly(typeof(PositionSample).Assembly.Location, new DecompiledCache(cacheRoot));
		int run = typeof(PositionSample).GetMethod(nameof(PositionSample.Run))!.MetadataToken;
		var position = await shown.FindPositionAsync(run, 0, TestContext.Current.CancellationToken);

		var pdbPath = await NewProvider().GetSymbolsAsync(shown.AssemblyFile, ReadMvid(shown.AssemblyFile), null, TestContext.Current.CancellationToken);

		using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(pdbPath!));
		var pdb = provider.GetMetadataReader();
		var method = pdb.GetMethodDebugInformation(MetadataTokens.MethodDefinitionHandle(run & 0xFFFFFF));
		var first = method.GetSequencePoints().First(point => !point.IsHidden);
		Assert.Equal((position!.FileName, position.Line, position.Column), (pdb.GetString(pdb.GetDocument(first.Document).Name), first.StartLine, first.StartColumn));
	}

	[Fact]
	public async Task AFileWithABreakpointGetsItsSymbolsBeforeAnybodyAskedForThem()
	{
		string source, folder;
		using (var shown = new DecompiledAssembly(LinqPath, new DecompiledCache(cacheRoot))) {
			source = await shown.EnsureFileAsync(shown.Files[0], TestContext.Current.CancellationToken);
			folder = shown.Folder;
		}
		// Chosen after the file was decompiled: the breakpoint is still in that file.
		choices = SymbolChoices.Default.With("AlwaysUseBraces", !SymbolChoices.Default.Get("AlwaysUseBraces"));
		var provider = NewProvider();

		var symbols = await provider.GetSymbolsOfSourceAsync(source, null, TestContext.Current.CancellationToken);

		Assert.Equal(ReadMvid(LinqPath), symbols!.Value.Mvid);
		Assert.Equal(folder, Path.GetDirectoryName(symbols.Value.PdbPath));
		Assert.Contains(ReadDocuments(symbols.Value.PdbPath), document => document.Name == source);
		Assert.Null(await provider.GetSymbolsOfSourceAsync(LinqPath, null, TestContext.Current.CancellationToken));
		Assert.Null(await provider.GetSymbolsOfSourceAsync("ilspy://System.Linq.dll/System.Linq.Enumerable.cs", null, TestContext.Current.CancellationToken));
		Assert.Null(await provider.GetSymbolsOfSourceAsync(Path.Combine(cacheRoot, "Other-1.0-00", "A.cs"), null, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task AnOpenAssemblyKeepsItsFiles_AfterAnotherChoiceAndForACopyOfIt()
	{
		string input = Path.Combine(cacheRoot, "input"), copy = Path.Combine(input, "bin", "System.Linq.dll");
		Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
		string opened = Path.Combine(input, "System.Linq.dll");
		File.Copy(LinqPath, opened);
		File.Copy(LinqPath, copy);
		// Beside the opened one only: it is part of what names the folder.
		File.WriteAllText(Path.ChangeExtension(opened, ".xml"), "<doc><assembly><name>System.Linq</name></assembly><members /></doc>");
		using var shown = new DecompiledAssembly(opened, new DecompiledCache(cacheRoot));
		var project = new ReadOnlyProject("System.Linq", shown.Folder, []) { DecompiledFrom = new DecompiledFrom("System.Linq", "1", new Version(1, 0), opened) };
		choices = SymbolChoices.Default.With("AlwaysUseBraces", !SymbolChoices.Default.Get("AlwaysUseBraces"));
		string? open, closed;
		ReadOnlyProjects.Open(project);
		try {
			open = await NewProvider().GetSymbolsAsync(copy, ReadMvid(copy), null, TestContext.Current.CancellationToken);
		} finally {
			ReadOnlyProjects.Close(project);
		}
		closed = await NewProvider().GetSymbolsAsync(copy, ReadMvid(copy), null, TestContext.Current.CancellationToken);

		Assert.Equal(shown.Folder, Path.GetDirectoryName(open));
		Assert.NotNull(closed);
		Assert.NotEqual(shown.Folder, Path.GetDirectoryName(closed));
	}

	[Fact]
	public async Task TheBranchThatEntersALoop_IsNotPartOfTheLoopsFirstStatement()
	{
		var mvid = ReadMvid(LinqPath);
		var pdbPath = await NewProvider().GetSymbolsAsync(LinqPath, mvid, null, TestContext.Current.CancellationToken);
		using var peReader = new PEReader(File.OpenRead(LinqPath));
		using var pdbProvider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(pdbPath!));
		var (metadata, pdb) = (peReader.GetMetadataReader(), pdbProvider.GetMetadataReader());

		int statements = 0;
		foreach (var handle in metadata.MethodDefinitions) {
			var method = metadata.GetMethodDefinition(handle);
			if (method.RelativeVirtualAddress == 0)
				continue;
			var il = peReader.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
			var points = pdb.GetMethodDebugInformation(handle).GetSequencePoints().ToList();
			for (int i = 0; i < points.Count; i++) {
				int end = i + 1 < points.Count ? points[i + 1].Offset : il.Length;
				// br.s (two bytes) to a place after a statement that has more than the branch
				if (points[i].IsHidden || il[points[i].Offset] != 0x2B)
					continue;
				int after = points[i].Offset + 2;
				Assert.False(after < end && after + (sbyte)il[after - 1] >= end, metadata.GetString(method.Name) + " IL_" + points[i].Offset.ToString("X4"));
			}
			statements += points.Count;
		}
		Assert.True(statements > 0);
	}

	[Fact]
	public async Task SymbolsThatAreThereAreUsedAsTheyAre()
	{
		string folder;
		using (var assembly = new DecompiledAssembly(LinqPath, new DecompiledCache(cacheRoot)))
			folder = assembly.Folder;
		string pdb = Path.Combine(folder, "symbols-1.pdb");
		File.WriteAllText(pdb, "written by another OpenDevelop");

		Assert.Equal(pdb, await NewProvider().GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), null, TestContext.Current.CancellationToken));
		Assert.Equal("written by another OpenDevelop", File.ReadAllText(pdb));
	}

	[Fact]
	public async Task AFolderGivenToTheDebuggerStays()
	{
		var pdb = await NewProvider().GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), null, TestContext.Current.CancellationToken);
		new DecompiledCache(cacheRoot).Trim(0);
		Assert.True(File.Exists(pdb));
	}

	[Fact]
	public async Task AMissingAssembly_HasNoSymbols()
	{
		var provider = NewProvider();
		Assert.Null(await provider.GetSymbolsAsync(Path.Combine(cacheRoot, "missing.dll"), Guid.NewGuid(), null, TestContext.Current.CancellationToken));
		Assert.Null(await provider.GetSymbolsAsync(null!, Guid.NewGuid(), null, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task ACancelledWait_DoesNotCancelTheGenerationForTheNextRequest()
	{
		var provider = NewProvider();
		using var cancelled = new CancellationTokenSource();
		cancelled.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), null, cancelled.Token));
		Assert.True(File.Exists(await provider.GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), null, TestContext.Current.CancellationToken)));
	}

	[Fact]
	public async Task TheUserCanStopTheGeneration_AndItIsNoFailure()
	{
		int stops = 0;
		var messages = new List<string>();
		var progress = new SynchronousProgress(messages.Add);
		var provider = new DecompiledSymbolProvider(cacheRoot, () => choices, (text, stop) => {
			Assert.Equal("Decompiling System.Linq.dll", text);
			if (++stops <= 4)
				stop.Cancel();
			return Task.FromResult<ICSharpCode.SharpDevelop.IProgressMonitor?>(null);
		});

		// More often than a failure is tried again.
		for (int i = 1; i <= 4; i++) {
			Assert.Null(await provider.GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), progress, TestContext.Current.CancellationToken));
			Assert.Contains("was canceled", messages[^1]);
		}
		Assert.True(File.Exists(await provider.GetSymbolsAsync(LinqPath, ReadMvid(LinqPath), progress, TestContext.Current.CancellationToken)));
		Assert.Equal(5, stops);
	}

	/// <summary>A minimal valid assembly with no debug directory at all (no CodeView entry), like one built with DebugType=none.</summary>
	static string WriteAssemblyWithoutADebugDirectory(string directory)
	{
		Directory.CreateDirectory(directory);
		var path = Path.Combine(directory, "NoDebugInfo.dll");
		var metadata = new MetadataBuilder();
		metadata.AddModule(0, metadata.GetOrAddString("NoDebugInfo.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
		metadata.AddAssembly(metadata.GetOrAddString("NoDebugInfo"), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
		metadata.AddTypeDefinition(0, default, metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
		var peBuilder = new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll), new MetadataRootBuilder(metadata), new BlobBuilder(), flags: CorFlags.ILOnly);
		var image = new BlobBuilder();
		peBuilder.Serialize(image);
		File.WriteAllBytes(path, image.ToArray());
		return path;
	}

	[Fact]
	public async Task AModuleWithoutACodeViewEntry_IsRefusedAndNotTriedAgain()
	{
		var assemblyPath = WriteAssemblyWithoutADebugDirectory(Path.Combine(cacheRoot, "input"));
		var provider = NewProvider();
		var messages = new List<string>();
		var progress = new SynchronousProgress(messages.Add);

		Assert.Null(await provider.GetSymbolsAsync(assemblyPath, ReadMvid(assemblyPath), progress, TestContext.Current.CancellationToken));
		Assert.Null(await provider.GetSymbolsAsync(assemblyPath, ReadMvid(assemblyPath), progress, TestContext.Current.CancellationToken));

		Assert.Contains("no debug directory entry", Assert.Single(messages));
	}

	sealed class SynchronousProgress(Action<string> report) : IProgress<string>
	{
		public void Report(string value) => report(value);
	}

	[Fact]
	public async Task AFailingGeneration_IsRetriedAFewTimesAndThenLeftAlone()
	{
		// Not an assembly at all: opening it throws, which is the exception path (a transient error looks the same to the provider)
		Directory.CreateDirectory(cacheRoot);
		var broken = Path.Combine(cacheRoot, "Broken.dll");
		File.WriteAllText(broken, "this is not a portable executable");
		var provider = NewProvider();
		var messages = new List<string>();
		var progress = new SynchronousProgress(messages.Add);

		for (int attempt = 1; attempt <= 3; attempt++) {
			Assert.Null(await provider.GetSymbolsAsync(broken, Guid.NewGuid(), progress, TestContext.Current.CancellationToken));
			Assert.Equal(attempt, messages.Count);
			Assert.Contains("attempt " + attempt + " of 3", messages[attempt - 1]);
		}
		// Enough: the adapter asks at every stop and a whole-module decompile is expensive
		Assert.Null(await provider.GetSymbolsAsync(broken, Guid.NewGuid(), progress, TestContext.Current.CancellationToken));
		Assert.Equal(3, messages.Count);
	}
}
