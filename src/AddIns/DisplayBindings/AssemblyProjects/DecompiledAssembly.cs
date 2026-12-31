#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.Util;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>One C# file of a decompiled assembly: the top-level types its name stands for (<c>List</c> and <c>List&lt;T&gt;</c> share one).</summary>
	public sealed record DecompiledFile(string RelativePath, string Namespace, IReadOnlyList<string> TypeNames)
	{
		internal IReadOnlyList<TypeDefinitionHandle> Types { get; init; } = Array.Empty<TypeDefinitionHandle>();
	}

	/// <summary>A decompiled file with the tree it was written from, whose nodes know their places in the file.</summary>
	/// <param name="Hash">SHA-256 of the file's bytes.</param>
	sealed record DecompiledTree(string FileName, byte[] Hash, SyntaxTree Tree, CSharpDecompiler Decompiler);

	/// <summary>How far <see cref="DecompiledAssembly.DecompileAllAsync"/> is.</summary>
	public readonly record struct DecompileProgress(int Done, int Total);

	/// <summary>
	/// An assembly as a folder of C# files, one per top-level type. The files are known from the metadata at once
	/// (<see cref="Files"/>); each is decompiled once, by whoever needs it first: <see cref="DecompileAllAsync"/> in the
	/// background or <see cref="EnsureFileAsync"/> for the file a user opens. A file appears in the folder only when it is whole, so
	/// a folder left by an interrupted run is continued. Nothing but these files comes out of the assembly: no resources, and no
	/// project, props or .editorconfig that a tool could act on.
	/// </summary>
	public sealed class DecompiledAssembly : IDisposable
	{
		readonly PEFile module;
		readonly DecompilerSettings settings;
		readonly IDebugInfoProvider? debugInfo;
		readonly object typeSystemLock = new(), reading = new();
		Task<DecompilerTypeSystem>? typeSystem;
		readonly Dictionary<string, Task> work = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, DecompiledFile> filesByPath;
		readonly Dictionary<TypeDefinitionHandle, DecompiledFile> filesByType;
		readonly CancellationTokenSource disposing = new();
		readonly IDisposable folderUse;
		readonly string cacheRoot;

		/// <param name="extraReferenceDirectories">Searched for references after the assembly's own folder and the .NET it targets.</param>
		/// <param name="choices">How the code is written. They hold until the assembly is closed, whatever is chosen meanwhile: one folder has one style.</param>
		/// <param name="pdbFile">The PDB with the names of local variables; null for the one in or beside the assembly. The folder is another one for other symbols.</param>
		public DecompiledAssembly(string assemblyFile, DecompiledCache cache, IEnumerable<string>? extraReferenceDirectories = null, DecompilerChoices? choices = null, string? pdbFile = null)
		{
			ArgumentNullException.ThrowIfNull(cache);
			AssemblyFile = Path.GetFullPath(assemblyFile);
			choices ??= DecompilerChoices.Default;
			settings = CreateSettings(choices);
			LanguageVersionText = choices.LanguageVersionText;
			module = ModuleFile.Open(AssemblyFile, out byte[] contentHash);
			try {
				debugInfo = settings.UseDebugSymbols ? AssemblySymbols.Load(module, pdbFile) : null;
				if (debugInfo != null)
					contentHash = SHA256.HashData([.. contentHash, .. HashFile(debugInfo.SourceFileName)]);
				// Other references can give other code: the folder is another one too.
				string? targetFramework = TargetFrameworks.Selected(AssemblyFile);
				if (targetFramework != null)
					contentHash = SHA256.HashData([.. contentHash, .. Encoding.UTF8.GetBytes(targetFramework)]);
				var standardFolders = StandardReferences.Folders(AssemblyFile, module, targetFramework);
				if (standardFolders.Count > 0)
					contentHash = SHA256.HashData([.. contentHash, .. Encoding.UTF8.GetBytes(string.Join('\n', standardFolders))]);
				var resolver = ModuleFile.Resolver(AssemblyFile, module, targetFramework);
				var forCode = ModuleFile.ResolverForCode(AssemblyFile, module, targetFramework, standardFolders);
				foreach (string directory in extraReferenceDirectories ?? Array.Empty<string>()) {
					resolver.AddSearchDirectory(directory);
					forCode.AddSearchDirectory(directory);
				}
				Resolver = resolver;
				resolverForCode = forCode;
				Name = module.Name;
				Version = module.Metadata.IsAssembly ? module.Metadata.GetAssemblyDefinition().Version : new Version(0, 0);
				DisplayVersion = FindDisplayVersion(module.Metadata) ?? Version.ToString();
				Files = FindFiles(module, settings);
				filesByPath = Files.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
				filesByType = Files.SelectMany(file => file.Types, (file, type) => (file, type)).ToDictionary(item => item.type, item => item.file);
				cacheRoot = cache.Root;
				(Folder, folderUse) = cache.Use(AssemblyFile, contentHash, Name, Version, module.Metadata.GetGuid(module.Metadata.GetModuleDefinition().Mvid), choices.Fingerprint, debugInfo != null ? pdbFile : null);
				Header = DecompiledCache.Header(Folder, FileHeader.Lines(AssemblyFile, Name, Version, DisplayVersion));
			} catch {
				folderUse?.Dispose();
				module.Dispose();
				throw;
			}
		}

		public string AssemblyFile { get; }
		/// <summary>The settings this assembly is decompiled with; not to be changed.</summary>
		internal DecompilerSettings Settings => settings;
		/// <summary>The C# version of the decompiled code, as the compiler's LangVersion.</summary>
		public string LanguageVersionText { get; }
		public string Name { get; }
		public Version Version { get; }
		/// <summary>The version people know it by, such as 13.0.3 for an assembly whose <see cref="Version"/> is 13.0.0.0.</summary>
		public string DisplayVersion { get; }
		/// <summary>The folder in the cache that holds the files.</summary>
		public string Folder { get; }
		public IReadOnlyList<DecompiledFile> Files { get; }
		/// <summary>The lines of the comment at the top of every file.</summary>
		public IReadOnlyList<string> Header { get; }
		/// <summary>Finds the assemblies with the code that runs: from them the user goes on to what is called.</summary>
		internal IAssemblyResolver Resolver { get; }
		/// <summary>Finds what the code is compiled against.</summary>
		readonly IAssemblyResolver resolverForCode;

		/// <summary>
		/// What the language service calls this project; there is no such file. The assembly's own name goes into it only when it is an ordinary file
		/// name: as a path it could be that of a project of the user, which this one would then replace.
		/// </summary>
		public string ProjectFile => Path.Combine(Folder, Path.ChangeExtension(SafePaths.FileName((Name.Contains(Path.DirectorySeparatorChar) ? "" : Name) + ".cs", Name), ".csproj"));

		public string FullPath(DecompiledFile file) => Path.Combine(Folder, file.RelativePath);

		/// <summary>
		/// The files of the assemblies this one references, as far as they are found, and of those they forward types to: the project's metadata references.
		/// At run time System.Runtime only forwards: without System.Private.CoreLib not even object would be known.
		/// </summary>
		public IReadOnlyList<string> ResolveReferences()
			=> Read(module => {
				var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var pending = new Queue<ICSharpCode.Decompiler.Metadata.AssemblyReference>(module.AssemblyReferences);
				while (pending.TryDequeue(out var reference)) {
					if (Resolver.Resolve(reference) is not { FileName: { } fileName } file || !files.Add(fileName))
						continue;
					foreach (var target in file.Metadata.ExportedTypes.Select(handle => file.Metadata.GetExportedType(handle)).Where(type => type.IsForwarder && type.Implementation.Kind == HandleKind.AssemblyReference)
						.Select(type => (AssemblyReferenceHandle)type.Implementation).Distinct())
						pending.Enqueue(new ICSharpCode.Decompiler.Metadata.AssemblyReference(file, target));
				}
				return files.ToArray();
			});

		/// <summary>Reads the module outside a decompilation, which <see cref="Dispose"/> would not wait for: its memory is gone afterwards.</summary>
		internal T Read<T>(Func<PEFile, T> read)
		{
			lock (reading) {
				disposing.Token.ThrowIfCancellationRequested();
				return read(module);
			}
		}

		static string? FindDisplayVersion(MetadataReader metadata)
		{
			if (!metadata.IsAssembly)
				return null;
			string? file = null, informational = null;
			foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes()) {
				try {
					var attribute = metadata.GetCustomAttribute(handle);
					string type = attribute.GetAttributeType(metadata).GetFullTypeName(metadata).ReflectionName;
					if (type is not ("System.Reflection.AssemblyInformationalVersionAttribute" or "System.Reflection.AssemblyFileVersionAttribute"))
						continue;
					var value = metadata.GetBlobReader(attribute.Value);
					// A prolog, then the one string.
					string? text = value.ReadUInt16() == 1 ? value.ReadSerializedString()?.Split('+')[0] : null;
					// It is shown to the user: nothing but what a version looks like.
					if (text is not { Length: > 0 and <= 40 } || !char.IsAsciiDigit(text[0]) || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
						continue;
					if (type.Contains("Informational"))
						informational = text;
					else
						file = text;
				} catch (BadImageFormatException) {
					// an attribute nobody can read says nothing
				}
			}
			return informational ?? file;
		}

		internal static DecompilerSettings CreateSettings(DecompilerChoices choices)
		{
			var settings = choices.CreateSettings();
			settings.ThrowOnAssemblyResolveErrors = false;
			settings.UseNestedDirectoriesForNamespaces = true;
			return settings;
		}

		static IReadOnlyList<DecompiledFile> FindFiles(PEFile module, DecompilerSettings settings)
		{
			var metadata = module.Metadata;
			return metadata.GetTopLevelTypeDefinitions()
				.Where(handle => IsShown(module, handle, settings))
				.Select(handle => (Handle: handle, Type: metadata.GetTypeDefinition(handle)))
				.Select(item => (item.Handle, Name: metadata.GetString(item.Type.Name), Namespace: metadata.GetString(item.Type.Namespace)))
				// Two names that differ only in case are one file on Windows and macOS.
				.GroupBy(item => RelativePath(item.Namespace, item.Name), StringComparer.OrdinalIgnoreCase)
				.Select(group => new DecompiledFile(group.Key, group.First().Namespace, group.Select(item => item.Name).ToArray()) {
					Types = group.Select(item => item.Handle).ToArray(),
				})
				.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		static bool IsShown(PEFile module, TypeDefinitionHandle handle, DecompilerSettings settings)
		{
			var type = module.Metadata.GetTypeDefinition(handle);
			string name = module.Metadata.GetString(type.Name);
			return name != "<Module>" && !CSharpDecompiler.MemberIsHidden(module, handle, settings);
		}

		static string RelativePath(string ns, string typeName)
		{
			int arity = typeName.IndexOf('`');
			string file = PathUtilities.CleanUpFileName(arity > 0 ? typeName.Substring(0, arity) : typeName, ".cs");
			return SafePaths.FileName(ns.Length == 0 ? file : Path.Combine(PathUtilities.NamespaceToDirectoryPath(ns), file), ns + "\n" + typeName);
		}

		/// <summary>
		/// Decompiles every file that is not in the folder yet, on at most <paramref name="threads"/> threads. A file that fails does not stop the others: its message
		/// is in the result, and the next <see cref="EnsureFileAsync"/> tries it again.
		/// </summary>
		public async Task<IReadOnlyDictionary<string, string>> DecompileAllAsync(int threads, IProgress<DecompileProgress>? progress, CancellationToken cancellationToken)
		{
			var failures = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			int done = 0;
			using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposing.Token);
			await Parallel.ForEachAsync(Files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads), CancellationToken = linked.Token }, async (file, token) => {
				try {
					await EnsureFileAsync(file, token).ConfigureAwait(false);
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					failures[file.RelativePath] = ex.Message;
				}
				progress?.Report(new DecompileProgress(Interlocked.Increment(ref done), Files.Count));
			}).ConfigureAwait(false);
			return failures;
		}

		/// <summary>The file, decompiled now when it is not in the folder yet. It does not wait for the other files' turn.</summary>
		public async Task<string> EnsureFileAsync(DecompiledFile file, CancellationToken cancellationToken = default)
		{
			string path = FullPath(file);
			SafePaths.DemandInside(cacheRoot, path);
			SafePaths.DemandInside(cacheRoot, SourceIndex.FileNameFor(path));
			if (File.Exists(path))
				return path;
			// One decompilation for everybody who asks; giving up waiting does not take it from the others.
			Task pending;
			lock (work) {
				if (!work.TryGetValue(file.RelativePath, out pending!))
					work.Add(file.RelativePath, pending = Task.Run(() => DecompileAsync(file, path), disposing.Token));
			}
			try {
				await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
			} finally {
				if (pending.IsCompleted) {
					lock (work) {
						if (work.TryGetValue(file.RelativePath, out var current) && current == pending)
							work.Remove(file.RelativePath);
					}
				}
			}
			return path;
		}

		/// <summary>The file at a full path below <see cref="Folder"/>, or null.</summary>
		public DecompiledFile? FindFile(string fullPath)
			=> filesByPath.GetValueOrDefault(Path.GetRelativePath(Folder, fullPath));

		/// <summary>The file of a top-level type, or null when it is not shown.</summary>
		internal DecompiledFile? FindFile(TypeDefinitionHandle topLevelType) => filesByType.GetValueOrDefault(topLevelType);

		/// <summary>
		/// Where a type or member is declared, or the statement at an IL offset of a method. It decompiles the file if it is not there yet, and
		/// only that one. What has no source of its own, such as a method the compiler made, is found at the type that holds it. Null when the
		/// token names nothing in this assembly.
		/// </summary>
		public async Task<SourcePosition?> FindPositionAsync(int metadataToken, int? ilOffset = null, CancellationToken cancellationToken = default)
		{
			var types = Read(_ => DeclaringTypes(metadataToken));
			if (types.Count == 0 || !filesByType.TryGetValue(types[^1], out var file))
				return null;
			string path = await EnsureFileAsync(file, cancellationToken).ConfigureAwait(false);
			var index = SourceIndex.TryRead(SourceIndex.FileNameFor(path));
			var position = index?.Find(metadataToken, ilOffset);
			foreach (var type in types)
				position ??= index?.Find(MetadataTokens.GetToken(type), null);
			return new SourcePosition(path, position?.Line ?? 1, position?.Column ?? 1);
		}

		/// <summary>
		/// The metadata token of the type or member at a place in one of the files: the last one declared at or before it, counting from the start of
		/// its name. Null when the file is not one of this assembly, or nothing is declared before the place.
		/// </summary>
		public async Task<int?> FindTokenAsync(string fileName, int line, int column, CancellationToken cancellationToken = default)
		{
			if (FindFile(fileName) is not { } file)
				return null;
			string path = await EnsureFileAsync(file, cancellationToken).ConfigureAwait(false);
			return SourceIndex.TryRead(SourceIndex.FileNameFor(path))?.FindToken(line, column);
		}

		/// <summary>The type the token names or that declares its member, then the types around it; empty when the token names nothing here.</summary>
		IReadOnlyList<TypeDefinitionHandle> DeclaringTypes(int metadataToken)
		{
			var metadata = module.Metadata;
			var types = new List<TypeDefinitionHandle>();
			try {
				var entity = MetadataTokens.EntityHandle(metadataToken);
				if (entity.IsNil || !MetadataTokens.TryGetTableIndex(entity.Kind, out var table) || MetadataTokens.GetRowNumber(entity) > metadata.GetTableRowCount(table))
					return types;
				var type = entity.Kind switch {
					HandleKind.TypeDefinition => (TypeDefinitionHandle)entity,
					HandleKind.MethodDefinition or HandleKind.FieldDefinition or HandleKind.PropertyDefinition or HandleKind.EventDefinition => (TypeDefinitionHandle)entity.GetDeclaringType(metadata),
					_ => default(TypeDefinitionHandle),
				};
				for (; !type.IsNil && !types.Contains(type); type = metadata.GetTypeDefinition(type).GetDeclaringType())
					types.Add(type);
			} catch (Exception ex) when (ex is ArgumentException or BadImageFormatException) {
				types.Clear();
			}
			return types;
		}

		/// <summary>One for all files, made when the first one is needed.</summary>
		internal Task<DecompilerTypeSystem> GetTypeSystemAsync()
		{
			lock (typeSystemLock)
				return typeSystem ??= Task.Run(() => DecompilerTypeSystem.CreateAsync(module, resolverForCode, settings));
		}

		/// <summary>
		/// Decompiles the file, also when it is in the folder already, for whoever needs more than its text: the debugger's symbols. Null when the file in the
		/// folder has another text, so that no place in the tree is one in the file. Dispose this assembly only after the last call has ended.
		/// </summary>
		internal async Task<DecompiledTree?> DecompileTreeAsync(DecompiledFile file)
		{
			string path = FullPath(file);
			SafePaths.DemandInside(cacheRoot, path);
			SafePaths.DemandInside(cacheRoot, SourceIndex.FileNameFor(path));
			var tree = await DecompileAsync(file, path).ConfigureAwait(false);
			return tree.Hash.AsSpan().SequenceEqual(HashFile(path)) ? tree : null;
		}

		static byte[] HashFile(string path)
		{
			using var stream = File.OpenRead(path);
			return SHA256.HashData(stream);
		}

		/// <summary>One that writes code as in the assembly's files.</summary>
		internal CSharpDecompiler CreateDecompiler(DecompilerTypeSystem types, CancellationToken cancellationToken)
		{
			var decompiler = new CSharpDecompiler(types, settings) { CancellationToken = cancellationToken, DebugInfoProvider = debugInfo };
			decompiler.AstTransforms.Add(new EscapeInvalidIdentifiers());
			return decompiler;
		}

		async Task<DecompiledTree> DecompileAsync(DecompiledFile file, string path)
		{
			var decompiler = CreateDecompiler(await GetTypeSystemAsync().ConfigureAwait(false), disposing.Token);
			SyntaxTree tree = decompiler.DecompileTypes(file.Types);
			FileHeader.AddTo(tree, Header);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			string index = SourceIndex.FileNameFor(path);
			try {
				using (var writer = new StreamWriter(temporary, append: false, Encoding.UTF8))
					tree.AcceptVisitor(new CSharpOutputVisitor(TokenWriter.WrapInWriterThatSetsLocationsInAST(new TextWriterTokenWriter(writer) { IndentationString = settings.CSharpFormattingOptions.IndentationString }), settings.CSharpFormattingOptions));
				var result = new DecompiledTree(path, HashFile(temporary), tree, decompiler);
				// The index first: where the source file is, everything is.
				string temporaryIndex = temporary + ".map";
				try {
					SourceIndex.Create(tree, decompiler).Write(temporaryIndex);
					File.Move(temporaryIndex, index, overwrite: true);
				} finally {
					DecompiledCache.DeleteFile(temporaryIndex);
				}
				// Read-only on disk too: the code is generated, and what an editor saved here would be lost with the cache.
				File.SetAttributes(temporary, FileAttributes.ReadOnly);
				try {
					File.Move(temporary, path);
				} catch (IOException) when (File.Exists(path)) {
					// Another OpenDevelop, or its debugger, wrote the same text first.
				}
				return result;
			} finally {
				DecompiledCache.DeleteFile(temporary);
			}
		}

		/// <summary>Done when <see cref="Dispose"/> has freed the module, which it does after the last decompilation has stopped.</summary>
		internal Task Released { get; private set; } = Task.CompletedTask;

		public void Dispose()
		{
			if (disposing.IsCancellationRequested)
				return;
			disposing.Cancel();
			Task[] running;
			lock (work)
				running = work.Values.ToArray();
			// The decompiler reads the module from memory the PEFile owns: free it only when nobody reads any more.
			Released = Task.WhenAll(running).ContinueWith(finished => {
				_ = finished.Exception;
				lock (reading)
					module.Dispose();
				folderUse.Dispose();
			}, TaskScheduler.Default);
		}
	}
}
