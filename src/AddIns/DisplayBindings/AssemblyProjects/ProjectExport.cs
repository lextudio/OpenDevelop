#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>A project is not written into a folder that has something in it.</summary>
	public sealed class FolderNotEmptyException(string folder) : IOException(folder + " is not empty.")
	{
		public string Folder { get; } = folder;
	}

	/// <summary>
	/// An assembly as a C# project in a folder the user chose: the source files, the resources and a project file. Unlike what
	/// <see cref="DecompiledAssembly"/> writes into the cache, it is meant to be built, changed and kept.
	/// </summary>
	public static class ProjectExport
	{
		/// <param name="ProjectFile">The project file that was written.</param>
		/// <param name="Errors">What could not be decompiled or written; the message stands in the file in its place.</param>
		public sealed record Result(string ProjectFile, IReadOnlyList<string> Errors);

		/// <summary>
		/// The project file for an assembly of this name in <paramref name="parentFolder"/>, in a folder of its own. The name is whatever its author
		/// or a package says, so it is not trusted: ".." must not lead out of the chosen folder.
		/// </summary>
		public static string ProjectFileFor(string parentFolder, string assemblyName)
			=> Path.Combine(parentFolder, WholeProjectDecompiler.CleanUpDirectoryName(assemblyName), WholeProjectDecompiler.CleanUpFileName(assemblyName, ".csproj"));

		/// <summary>
		/// Writes the project. It never writes into a folder with something in it, or through a link: throws a <see cref="FolderNotEmptyException"/> or another <see cref="IOException"/> then. When it
		/// is canceled or fails, what it has written is removed.
		/// </summary>
		public static Task<Result> SaveAsync(string assemblyFile, string parentFolder, DecompilerSettings settings, IProgress<DecompilationProgress>? progress, CancellationToken cancellationToken) => Task.Run(() => {
			using var module = ModuleFile.Open(assemblyFile);
			string projectFile = ProjectFileFor(Path.GetFullPath(parentFolder), module.Name);
			string folder = Path.GetDirectoryName(projectFile)!;
			SafePaths.DemandInside(parentFolder, projectFile);
			if (File.Exists(folder) || Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
				throw new FolderNotEmptyException(folder);
			bool existed = Directory.Exists(folder), done = false;
			Directory.CreateDirectory(folder);
			try {
				var resolver = new UniversalAssemblyResolver(assemblyFile, throwOnError: false, module.DetectTargetFrameworkId());
				var decompiler = new WholeProjectDecompiler(settings, resolver, projectWriter: null, assemblyReferenceClassifier: resolver, debugInfoProvider: null) {
					MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
					ProgressIndicator = progress,
				};
				decompiler.DecompileProject(module, folder, cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				done = true;
				return new Result(projectFile, decompiler.Errors.Select(error => error.Message).ToArray());
			} finally {
				if (!done) {
					// The folder was empty or not there: everything in it is ours.
					Directory.Delete(folder, recursive: true);
					if (existed)
						Directory.CreateDirectory(folder);
				}
			}
		}, cancellationToken);
	}
}
