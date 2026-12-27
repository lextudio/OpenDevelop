using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests
{
	public class PositionSample
	{
		public int Field;
		public event EventHandler Happened;
		public int Property { get; set; }
		public int this[int index] => index + 1;
		public int Run(int count)
		{
			for (int i = 0; i < count; i++)
				Field += i;
			Happened?.Invoke(this, EventArgs.Empty);
			return Field;
		}
		public async Task<int> Later(int count)
		{
			await Task.Delay(count);
			return count;
		}
		public class Inner { }
	}

	/// <summary>An assembly as a folder of files, its cache, and the read-only projects of the IDE.</summary>
	public sealed class AssemblyProjectsTests : IDisposable
	{
		readonly string root = Path.Combine(Path.GetTempPath(), "od-assembly-projects-" + Guid.NewGuid().ToString("N"));
		// Small, with namespaces, generic types and nested ones.
		static readonly string Sample = typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceProjectSnapshot).Assembly.Location;

		public void Dispose()
		{
			if (!Directory.Exists(root))
				return;
			foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
				File.SetAttributes(file, FileAttributes.Normal);
			Directory.Delete(root, true);
		}

		static int WithALocalOfItsOwn(int[] numbers)
		{
			int runningTotalOfTheTest = 0;
			foreach (int number in numbers)
				runningTotalOfTheTest += number * number;
			return runningTotalOfTheTest;
		}

		[Fact]
		public async Task TheDownload_HasAllFilesAlsoThoseNotDecompiledYet()
		{
			using var assembly = new DecompiledAssembly(Sample, new DecompiledCache(root));
			await assembly.EnsureFileAsync(assembly.Files[0], TestContext.Current.CancellationToken);

			var (content, failures) = await SourceArchive.CreateAsync(assembly, 2, null, TestContext.Current.CancellationToken);

			Assert.Empty(failures);
			using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(content));
			Assert.Equal(assembly.Files.Select(file => assembly.Name + "/" + file.RelativePath.Replace('\\', '/')), archive.Entries.Select(entry => entry.FullName));
			using var reader = new StreamReader(archive.Entries[^1].Open());
			Assert.Equal(File.ReadAllText(assembly.FullPath(assembly.Files[^1])), reader.ReadToEnd());
			Assert.Equal(assembly.Name + "." + assembly.DisplayVersion + ".zip", SourceArchive.FileNameFor(assembly));
		}

		[Theory]
		[InlineData("native.dll", true)]
		[InlineData("damaged.exe", false)]
		public void AFileWithoutAnAssembly_IsTakenOnlyWhenNoEditorWantsIt(string name, bool isNative)
		{
			string folder = Directory.CreateTempSubdirectory("NoAssembly-").FullName;
			try {
				string file = Path.Combine(folder, name), assembly = typeof(AssemblyProjectDisplayBinding).Assembly.Location;
				if (isNative) {
					byte[] image = File.ReadAllBytes(assembly);
					using (var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image)))
						Array.Clear(image, reader.PEHeaders.PEHeaderStartOffset + (reader.PEHeaders.PEHeader!.Magic == System.Reflection.PortableExecutable.PEMagic.PE32Plus ? 224 : 208), 8); // the entry that makes it managed
					File.WriteAllBytes(file, image);
				} else {
					File.WriteAllBytes(file, File.ReadAllBytes(assembly)[..5000]);
				}
				var binding = new AssemblyProjectDisplayBinding();
				double Rank(string path) => binding.AutoDetectFileContent(ICSharpCode.Core.FileName.Create(path), Stream.Null, "application/octet-stream");
				Assert.False(binding.IsPreferredBindingForFile(ICSharpCode.Core.FileName.Create(file)));
				Assert.True(binding.CanCreateContentForFile(ICSharpCode.Core.FileName.Create(file)));
				// The text editor gives 0 to what is no text, and an editor for any file, such as the hex editor, 0.1.
				Assert.InRange(Rank(file), 0.01, 0.09);
				Assert.True(binding.IsPreferredBindingForFile(ICSharpCode.Core.FileName.Create(assembly)));
				Assert.Equal(1, Rank(assembly));
			} finally {
				Directory.Delete(folder, true);
			}
		}

		/// <summary>ILSpy's "Set Target Framework": the references are those of that framework, and the files lie in a folder of their own.</summary>
		[Fact]
		public void TargetFrameworkTheUserSet_IsUsedForTheReferences()
		{
			string copy = Path.Combine(root, "alone", Path.GetFileName(Sample));
			Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
			File.Copy(Sample, copy);
			var cache = new DecompiledCache(Path.Combine(root, "cache"));
			Assert.StartsWith(".NETCoreApp,Version=v", TargetFrameworks.Detect(copy));
			using var before = new DecompiledAssembly(copy, cache);
			try {
				TargetFrameworks.Select(copy, ".NETCoreApp,Version=v8.0");
				using var set = new DecompiledAssembly(copy, cache);
				Assert.NotEqual(before.Folder, set.Folder);
				// What is found depends on what is installed; so the framework the engine searches is read from it.
				Assert.Equal(8, SearchedVersion(set).Major);
				Assert.True(SearchedVersion(before).Major >= 11);
			} finally {
				TargetFrameworks.Select(copy, null);
			}
			using var reset = new DecompiledAssembly(copy, cache);
			Assert.Equal(before.Folder, reset.Folder);

			static Version SearchedVersion(DecompiledAssembly assembly)
				=> (Version)assembly.Resolver.GetType().GetField("targetFrameworkVersion", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(assembly.Resolver)!;
		}

		/// <summary>ILSpy names local variables as the PDB does: the one beside the assembly, or one selected elsewhere. The debugger must find the same folder.</summary>
		[Fact]
		public async Task LocalsHaveTheirNamesFromTheSymbols()
		{
			// In two parts, because the code searched has this method too.
			string name = string.Concat("runningTotal", "OfTheTest");
			string tests = typeof(AssemblyProjectsTests).Assembly.Location;
			string alone = Path.Combine(root, "alone", Path.GetFileName(tests)), pdb = Path.Combine(root, "elsewhere", "symbols.pdb");
			Directory.CreateDirectory(Path.GetDirectoryName(alone)!);
			Directory.CreateDirectory(Path.GetDirectoryName(pdb)!);
			File.Copy(tests, alone);
			File.Copy(Path.ChangeExtension(tests, ".pdb"), pdb);
			var cache = new DecompiledCache(Path.Combine(root, "cache"));

			// The same content and symbols as the selected one, which would be found in this folder.
			using var beside = new DecompiledAssembly(tests, new DecompiledCache(Path.Combine(root, "cache of the original")));
			using var none = new DecompiledAssembly(alone, cache);
			using var selected = new DecompiledAssembly(alone, cache, pdbFile: pdb);
			Assert.Contains(name, await TextAsync(beside));
			Assert.DoesNotContain(name, await TextAsync(none));
			string file = await PathAsync(selected);
			Assert.Contains(name, File.ReadAllText(file));
			Assert.NotEqual(none.Folder, selected.Folder);
			Assert.Equal(pdb, cache.FindOrigin(file)!.PdbFile);
			Assert.Null(cache.FindOrigin(await PathAsync(none))!.PdbFile);
			// It can be built again meanwhile.
			using (new FileStream(pdb, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

			static Task<string> PathAsync(DecompiledAssembly assembly)
				=> assembly.EnsureFileAsync(assembly.Files.Single(file => file.TypeNames.Contains(nameof(AssemblyProjectsTests))), TestContext.Current.CancellationToken);
			static async Task<string> TextAsync(DecompiledAssembly assembly) => File.ReadAllText(await PathAsync(assembly));
		}

		[Fact]
		public async Task EveryTypeGetsAFileAndProgressIsReal()
		{
			using var assembly = new DecompiledAssembly(Sample, new DecompiledCache(root));
			var reports = new List<DecompileProgress>();
			var failures = await assembly.DecompileAllAsync(4, new Sink(reports), TestContext.Current.CancellationToken);

			Assert.Empty(failures);
			Assert.Equal(Enumerable.Range(1, assembly.Files.Count), reports.Select(report => report.Done).Order());
			Assert.All(assembly.Files, file => Assert.True(File.Exists(assembly.FullPath(file)), file.RelativePath));
			var snapshot = Assert.Single(assembly.Files, file => file.TypeNames.Contains("LanguageServiceProjectSnapshot"));
			Assert.Equal(Path.Combine("ICSharpCode", "SharpDevelop", "LanguageServices", "LanguageServiceProjectSnapshot.cs"), snapshot.RelativePath);
			string path = assembly.FullPath(snapshot);
			Assert.Contains("class LanguageServiceProjectSnapshot", File.ReadAllText(path));
			Assert.All(assembly.Files, file => Assert.Equal(assembly.Header.Select(line => "// " + line), File.ReadLines(assembly.FullPath(file)).Take(4)));
			Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
			Assert.Equal(snapshot, assembly.FindFile(path));
			Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
		}

		[Fact]
		public void TheReferencesIncludeWhatAFacadeForwardsTo()
		{
			using var assembly = new DecompiledAssembly(typeof(System.Linq.Enumerable).Assembly.Location, new DecompiledCache(root));
			var references = assembly.ResolveReferences();
			var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("A", references: references.Select(file => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(file)));
			Assert.NotEqual(Microsoft.CodeAnalysis.TypeKind.Error, compilation.GetSpecialType(Microsoft.CodeAnalysis.SpecialType.System_Object).TypeKind);
			Assert.Equal(references.Count, references.Distinct(StringComparer.OrdinalIgnoreCase).Count());
		}

		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void AFileThatIsNoAssemblyIsNotLeftOpen(bool native)
		{
			string file = Path.Combine(root, "Native.dll");
			Directory.CreateDirectory(root);
			var image = File.ReadAllBytes(Sample);
			if (native) {
				// Without the entry of the CLI header it is an ordinary DLL.
				using var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image));
				bool plus = reader.PEHeaders.PEHeader!.Magic == System.Reflection.PortableExecutable.PEMagic.PE32Plus;
				Array.Clear(image, reader.PEHeaders.PEHeaderStartOffset + (plus ? 112 : 96) + 14 * 8, 8);
				File.WriteAllBytes(file, image);
			} else {
				File.WriteAllBytes(file, image[..600]);
			}

			Assert.ThrowsAny<Exception>(() => new DecompiledAssembly(file, new DecompiledCache(Path.Combine(root, "cache"))));
			// Fails while anybody has the file open.
			using var alone = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		}

		[Fact]
		public void OpenAssembliesAreRememberedUntilTheyAreClosed()
		{
			var properties = new ICSharpCode.Core.Properties();
			new RememberedAssemblies(properties).Save(["/a.dll", "/b.dll", "/c.dll"]);

			var next = new RememberedAssemblies(properties);
			Assert.Equal(["/a.dll", "/b.dll", "/c.dll"], next.Restore());
			// The IDE can end, or the user open another one, while they are opened again.
			next.Done("/a.dll", ["/a.dll"]);
			next.Save(["/a.dll", "/d.dll"]);
			Assert.Equal(["/a.dll", "/d.dll", "/b.dll", "/c.dll"], new RememberedAssemblies(properties).Restore());
			// One is gone, one is opened, one is closed.
			next.Done("/b.dll", ["/a.dll", "/d.dll"]);
			next.Done("/c.dll", ["/a.dll", "/d.dll", "/c.dll"]);
			next.Save(["/d.dll", "/c.dll"]);
			Assert.Equal(["/d.dll", "/c.dll"], new RememberedAssemblies(properties).Restore());
		}

		[Fact]
		public async Task AnInterruptedRunIsContinued()
		{
			var cache = new DecompiledCache(root);
			string folder, first;
			using (var assembly = new DecompiledAssembly(Sample, cache)) {
				folder = assembly.Folder;
				first = await assembly.EnsureFileAsync(assembly.Files[0], TestContext.Current.CancellationToken);
				using var canceled = new CancellationTokenSource();
				canceled.Cancel();
				await Assert.ThrowsAnyAsync<OperationCanceledException>(() => assembly.DecompileAllAsync(2, null, canceled.Token));
			}
			var written = File.GetLastWriteTimeUtc(first);
			using (var again = new DecompiledAssembly(Sample, cache)) {
				Assert.Equal(folder, again.Folder);
				Assert.Empty(await again.DecompileAllAsync(4, null, TestContext.Current.CancellationToken));
				Assert.All(again.Files, file => Assert.True(File.Exists(again.FullPath(file))));
				Assert.Equal(written, File.GetLastWriteTimeUtc(first));
			}
		}

		[Fact]
		public void AnotherContentOfTheSameAssemblyIsAnotherFolder()
		{
			var cache = new DecompiledCache(root);
			Directory.CreateDirectory(root);
			string copy = Path.Combine(root, "copy.dll");
			File.Copy(Sample, copy);
			// The module version id stays; a tool that rewrites an assembly may keep it.
			using (var stream = new FileStream(copy, FileMode.Append))
				stream.WriteByte(0);
			using var original = new DecompiledAssembly(Sample, cache);
			using var rewritten = new DecompiledAssembly(copy, cache);
			Assert.NotEqual(original.Folder, rewritten.Folder);
		}

		[Fact]
		public async Task AnotherVersionOfCSharpIsAnotherFolderWithOtherCode()
		{
			var cache = new DecompiledCache(root);
			using var latest = new DecompiledAssembly(Sample, cache);
			using var old = new DecompiledAssembly(Sample, cache, choices: DecompilerChoices.Default with { LanguageVersionName = "CSharp9_0" });
			using var same = new DecompiledAssembly(Sample, cache, choices: DecompilerChoices.Default with { LanguageVersionName = "CSharp9_0" });
			Assert.NotEqual(latest.Folder, old.Folder);
			Assert.Equal(old.Folder, same.Folder);
			Assert.Equal("preview", latest.LanguageVersionText);
			Assert.Equal("9.0", old.LanguageVersionText);
			Assert.Contains("namespace ICSharpCode.SharpDevelop.LanguageServices;", await Code(latest));
			Assert.DoesNotContain("namespace ICSharpCode.SharpDevelop.LanguageServices;", await Code(old));

			static async Task<string> Code(DecompiledAssembly assembly) => File.ReadAllText(await assembly.EnsureFileAsync(
				assembly.Files.Single(file => file.TypeNames.Contains("LanguageServiceProjectSnapshot")), TestContext.Current.CancellationToken));
		}

		[Fact]
		public void AnAssemblyWithDocumentationBesideItHasAFolderOfItsOwn()
		{
			string Copy(string name)
			{
				string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, name)).FullName, Path.GetFileName(Sample));
				File.Copy(Sample, file);
				return file;
			}
			string plain = Copy("plain"), same = Copy("same"), documented = Copy("documented");
			File.WriteAllText(Path.ChangeExtension(documented, ".xml"), "<doc><members /></doc>");
			var cache = new DecompiledCache(Path.Combine(root, "cache"));
			using var first = new DecompiledAssembly(plain, cache);
			using var second = new DecompiledAssembly(same, cache);
			using var third = new DecompiledAssembly(documented, cache);
			Assert.Equal(first.Folder, second.Folder);
			Assert.NotEqual(first.Folder, third.Folder);
			// The files are the same ones, so they name one place.
			Assert.Equal(first.Header, second.Header);
			Assert.Contains(FileHeaderTests.Shown(plain), first.Header[1]);
			Assert.Contains(FileHeaderTests.Shown(documented), third.Header[1]);
		}

		/// <summary>The user builds the project of an open assembly. On Windows a file that is open can be neither written nor deleted.</summary>
		[Fact]
		public async Task AnOpenAssemblyAndItsReferencesCanBeBuiltAgain()
		{
			string folder = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
			string Copy(string source)
			{
				string file = Path.Combine(folder, Path.GetFileName(source));
				File.Copy(source, file);
				return file;
			}
			string main = Copy(typeof(DecompiledAssembly).Assembly.Location), reference = Copy(typeof(ICSharpCode.Decompiler.Metadata.PEFile).Assembly.Location);
			using var assembly = new DecompiledAssembly(main, new DecompiledCache(Path.Combine(root, "cache")));
			Assert.Contains(reference, assembly.ResolveReferences());
			var token = TestContext.Current.CancellationToken;
			await assembly.EnsureFileAsync(assembly.Files[0], token);
			foreach (string file in new[] { main, reference }) {
				using (var stream = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.None))
					stream.SetLength(0);
				File.Delete(file);
			}
			// What is open goes on with what it was opened with, method bodies included.
			var last = assembly.Files.Single(file => file.TypeNames.Contains(nameof(DecompiledCache)));
			Assert.Contains("SHA256", await File.ReadAllTextAsync(await assembly.EnsureFileAsync(last, token), token));
		}

		[Fact]
		public void TrimKeepsWhatIsOpenAndWhatWasOpenedLast()
		{
			var cache = new DecompiledCache(root);
			using var open = new DecompiledAssembly(Sample, cache);
			Fill(open.Folder);
			File.SetLastWriteTimeUtc(Path.Combine(open.Folder, ".in-use"), DateTime.UtcNow.AddDays(-9));
			string older = Folder("older", 3), newer = Folder("newer", 1);
			cache.Trim(1500);
			Assert.True(Directory.Exists(open.Folder));
			Assert.True(Directory.Exists(newer));
			Assert.False(Directory.Exists(older));

			string Folder(string name, int daysAgo)
			{
				string folder = Path.Combine(root, name);
				Directory.CreateDirectory(folder);
				Fill(folder);
				File.WriteAllText(Path.Combine(folder, ".in-use"), "");
				File.SetLastWriteTimeUtc(Path.Combine(folder, ".in-use"), DateTime.UtcNow.AddDays(-daysAgo));
				return folder;
			}
			static void Fill(string folder)
			{
				File.WriteAllBytes(Path.Combine(folder, "a.cs"), new byte[1000]);
				File.SetAttributes(Path.Combine(folder, "a.cs"), FileAttributes.ReadOnly);
			}
		}

		[Fact]
		public void AReadOnlyProjectOwnsTheFilesBelowItsFolder()
		{
			string folder = Path.Combine(root, "Lib");
			var project = new ReadOnlyProject("Lib 1.0", folder, new[] { "A.cs" });
			Assert.True(ReadOnlyProjects.Open(project));
			try {
				Assert.False(ReadOnlyProjects.Open(new ReadOnlyProject("again", folder + Path.DirectorySeparatorChar, Array.Empty<string>())));
				Assert.Same(project, ReadOnlyProjects.Find(Path.Combine(folder, "N", "A.cs")));
				Assert.Null(ReadOnlyProjects.Find(folder + "2" + Path.DirectorySeparatorChar + "A.cs"));
				Assert.Null(ReadOnlyProjects.Find(null));
			} finally {
				Assert.True(ReadOnlyProjects.Close(project));
			}
			Assert.Null(ReadOnlyProjects.Find(Path.Combine(folder, "A.cs")));
			Assert.False(ReadOnlyProjects.Close(project));
		}

		[Fact]
		public async Task NoNameInAnAssemblyLeavesTheFolderOrBecomesAnotherKindOfFile()
		{
			string cacheRoot = Path.Combine(root, "cache");
			using var assembly = new DecompiledAssembly(WriteHostileAssembly(), new DecompiledCache(cacheRoot));
			await assembly.DecompileAllAsync(4, null, TestContext.Current.CancellationToken);

			Assert.Equal(21, assembly.Files.Sum(file => file.TypeNames.Count));
			Assert.All(assembly.Files, file => {
				Assert.EndsWith(".cs", file.RelativePath);
				Assert.StartsWith(assembly.Folder + Path.DirectorySeparatorChar, Path.GetFullPath(assembly.FullPath(file)));
				Assert.All(file.RelativePath.Split(Path.DirectorySeparatorChar), part => {
					Assert.InRange(part.Length, 1, 100);
					Assert.DoesNotMatch(@"[\\/:*?""<>|\p{Cc}\p{Cf}]|^[. ]|[. ]$|^(?i:con|aux|nul|prn|com\d|lpt\d)(\.|$)", part);
				});
			});
			// Nothing else was written, neither here nor beside the cache.
			Assert.All(Directory.GetFiles(cacheRoot, "*", SearchOption.AllDirectories), file => Assert.True(file.EndsWith(".cs") || file.EndsWith(".cs.map") || Path.GetFileName(file) is ".in-use" or ".header", file));
			Assert.Equal(new[] { "Hostile.dll", "cache" }.Order(StringComparer.Ordinal), Directory.GetFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
		}

		[Fact]
		public async Task TheNameOfAnAssemblyIsNotThePathOfAnotherProject()
		{
			var cache = new DecompiledCache(Path.Combine(root, "cache"));
			foreach (string name in new[] { "/home/user/App", "../../../App", "a/b", "C:\\App", "..", "Plain" }) {
				using var assembly = new DecompiledAssembly(WriteHostileAssembly(name), cache);
				Assert.Equal(name, assembly.Name);
				Assert.Equal(assembly.Folder, Path.GetDirectoryName(Path.GetFullPath(assembly.ProjectFile)));
				Assert.EndsWith(".csproj", assembly.ProjectFile);
				Assert.Equal(name == "Plain", Path.GetFileName(assembly.ProjectFile) == "Plain.csproj");
			}
			var closed = new DecompiledAssembly(Sample, cache);
			closed.Dispose();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closed.FindPositionAsync(0x02000002, null, TestContext.Current.CancellationToken));
			Assert.ThrowsAny<OperationCanceledException>(() => closed.ResolveReferences());
		}

		[Theory]
		[InlineData("13.0.3+0a2e291c0d9c0c7675d445703e51750363a549ef", "13.0.3.27908", "13.0.3")]
		[InlineData(null, "13.0.3.27908", "13.0.3.27908")]
		[InlineData("1.2.0-rc.1", null, "1.2.0-rc.1")]
		[InlineData("<b>9</b>", "../9", "0.0.0.0")]
		[InlineData(null, null, "0.0.0.0")]
		public void TheVersionShownIsTheOnePeopleKnow(string informational, string file, string expected)
		{
			using var assembly = new DecompiledAssembly(WriteHostileAssembly(attributes: builder => {
				Add(typeof(System.Reflection.AssemblyInformationalVersionAttribute), informational);
				Add(typeof(System.Reflection.AssemblyFileVersionAttribute), file);

				void Add(Type type, string value)
				{
					if (value != null)
						builder.SetCustomAttribute(new System.Reflection.Emit.CustomAttributeBuilder(type.GetConstructor(new[] { typeof(string) }), new object[] { value }));
				}
			}), new DecompiledCache(Path.Combine(root, "cache")));
			Assert.Equal(expected, assembly.DisplayVersion);
		}

		[Fact]
		public async Task LinksInTheCacheAreNotFollowed()
		{
			Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege on Windows.");
			var cache = new DecompiledCache(Path.Combine(root, "cache"));
			string outside = Path.Combine(root, "outside");
			Directory.CreateDirectory(outside);
			File.WriteAllText(Path.Combine(outside, "LanguageServiceProjectSnapshot.cs"), "// not decompiled");
			string folder;
			using (var assembly = new DecompiledAssembly(Sample, cache)) {
				folder = assembly.Folder;
				var file = assembly.Files.Single(f => f.TypeNames.Contains("LanguageServiceProjectSnapshot"));
				string parent = Path.GetDirectoryName(assembly.FullPath(file));
				Directory.CreateDirectory(Path.GetDirectoryName(parent));
				Directory.CreateSymbolicLink(parent, outside);
				await Assert.ThrowsAsync<IOException>(() => assembly.EnsureFileAsync(file, TestContext.Current.CancellationToken));
			}
			Directory.CreateSymbolicLink(Path.Combine(cache.Root, "linked"), outside);
			// The folder is let go of a moment after Dispose.
			for (int i = 0; i < 100 && Directory.Exists(folder); i++) {
				cache.Trim(0);
				await Task.Delay(50, TestContext.Current.CancellationToken);
			}
			Assert.Single(Directory.GetFiles(outside));
			Assert.True(Directory.Exists(Path.Combine(cache.Root, "linked")));

			Assert.False(Directory.Exists(folder));
			Directory.CreateSymbolicLink(folder, outside);
			Assert.Throws<IOException>(() => new DecompiledAssembly(Sample, cache));
		}

		[Fact]
		public async Task TokensLeadToDeclarationsAndStatements_AlsoInALaterSession()
		{
			var cache = new DecompiledCache(root);
			string target = typeof(PositionSample).Assembly.Location;
			var type = typeof(PositionSample);
			for (int session = 0; session < 2; session++) {
				using var assembly = new DecompiledAssembly(target, cache);
				await Check(assembly, type.MetadataToken, null, "class PositionSample");
				await Check(assembly, type.GetNestedType("Inner").MetadataToken, null, "class Inner");
				await Check(assembly, type.GetField("Field").MetadataToken, null, "int Field");
				await Check(assembly, type.GetEvent("Happened").MetadataToken, null, "Happened");
				await Check(assembly, type.GetProperty("Property").MetadataToken, null, "Property");
				await Check(assembly, type.GetProperty("Item").MetadataToken, null, "this[");
				await Check(assembly, type.GetMethod("get_Item").MetadataToken, 0, "index + 1");
				var run = type.GetMethod("Run");
				await Check(assembly, run.MetadataToken, null, "Run(");
				await Check(assembly, run.MetadataToken, run.GetMethodBody().GetILAsByteArray().Length - 1, "return");
				// An async method's code is in the MoveNext the compiler made, a lambda's in a nested type.
				var moveNext = type.GetNestedTypes(System.Reflection.BindingFlags.NonPublic).Single(t => t.Name.Contains("Later"))
					.GetMethod("MoveNext", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
				await Check(assembly, moveNext.MetadataToken, 0, "await", "Later", "num", "{");
				Assert.Null(await assembly.FindPositionAsync(0x02FFFFFF, null, TestContext.Current.CancellationToken));
				Assert.Null(await assembly.FindPositionAsync(0x01000001, null, TestContext.Current.CancellationToken));
				string source = Assert.Single(Directory.GetFiles(assembly.Folder, "*.cs", SearchOption.AllDirectories));
				Assert.Null(await assembly.FindTokenAsync(source, 1, 1, TestContext.Current.CancellationToken));
				Assert.Null(await assembly.FindTokenAsync(target, 1, 1, TestContext.Current.CancellationToken));
				Assert.Null(await assembly.FindPositionAsync(-1, null, TestContext.Current.CancellationToken));
				// Only the one file was needed.
				Assert.Single(Directory.GetFiles(assembly.Folder, "*.cs", SearchOption.AllDirectories));
			}

			static async Task Check(DecompiledAssembly assembly, int token, int? offset, params string[] expected)
			{
				var position = await assembly.FindPositionAsync(token, offset, TestContext.Current.CancellationToken);
				Assert.NotNull(position);
				string line = File.ReadAllLines(position.FileName)[position.Line - 1];
				// And back: the place of a declaration names it.
				if (offset == null)
					Assert.Equal(token, await assembly.FindTokenAsync(position.FileName, position.Line, position.Column, TestContext.Current.CancellationToken));
				Assert.True(position.Line > 1 && expected.Any(line.Contains), $"{token:X8}+{offset} is at {position.Line},{position.Column}: {line}");
				Assert.InRange(position.Column, 1, line.Length);
			}
		}

		static readonly string LongName = new('x', 900);

		/// <summary>An assembly made to escape: types whose names are paths, devices, streams, links' names and very long ones.</summary>
		string WriteHostileAssembly(string assemblyName = "Hostile", Action<System.Reflection.Emit.PersistedAssemblyBuilder> attributes = null)
		{
			var builder = new System.Reflection.Emit.PersistedAssemblyBuilder(new System.Reflection.AssemblyName { Name = assemblyName }, typeof(object).Assembly);
			attributes?.Invoke(builder);
			var module = builder.DefineDynamicModule("Hostile");
			foreach (string name in new[] { "Plain", "/etc/passwd", "../../../escaped", "..\\..\\escaped2", "C:\\Windows\\x", "\\\\server\\share\\x", "Stream:hidden",
				"trailing ", "new\nline", "right\u202Eto left", ".editorconfig", "Directory.Build.props", LongName })
				module.DefineType(name).CreateType();
			foreach (string ns in new[] { "...", "/abs", "a..b", "CON", "aux.x", "COM1", ".git.hooks", LongName })
				module.DefineType(ns + ".In").CreateType();
			Directory.CreateDirectory(root);
			string path = Path.Combine(root, "Hostile.dll");
			builder.Save(path);
			return path;
		}

		sealed class Sink(List<DecompileProgress> reports) : IProgress<DecompileProgress>
		{
			public void Report(DecompileProgress value) { lock (reports) reports.Add(value); }
		}
	}
}
