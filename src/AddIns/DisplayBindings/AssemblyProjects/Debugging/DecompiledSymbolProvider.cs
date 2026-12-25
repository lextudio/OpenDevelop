#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// Supplies the debugger with symbols for an assembly that has none: a portable PDB whose documents are the decompiled files in the folder of
	/// <see cref="DecompiledCache"/>, the same files the IDE shows for the assembly, so the debugger stops, steps and sets breakpoints in them like in any
	/// source file. The PDB lies in that folder too. An option of the decompiler switches it off. doc/technotes/decompiled-debugging.md.
	/// </summary>
	public sealed class DecompiledSymbolProvider : IDecompiledSymbolProvider
	{
		/// <summary>Its number goes up when the PDB is written differently. An assembly's own name is not used: it can be anything.</summary>
		internal const string PdbName = "symbols-1.pdb";
		const int MaxAttempts = 3;

		readonly DecompiledCache cache;
		readonly Func<DecompilerChoices> choices;
		readonly Func<string, CancellationTokenSource, Task<IProgressMonitor?>>? showProgress;

		// One generation per module at a time: a stop, a step and a breakpoint can ask for the same one together.
		readonly object sync = new();
		readonly Dictionary<(string AssemblyFile, string Settings, string? PdbFile), Task<string?>> inFlight = new();
		// The adapter asks again at every stop. A module that can never get symbols is refused for the rest of the process. Any other failure may pass (disk
		// full, a locked file), so it is tried again, but not for ever: decompiling a whole module is expensive.
		readonly Dictionary<string, int> failures = new(StringComparer.Ordinal);
		// Folders the debugger was given stay until the IDE ends, however full the cache is.
		readonly Dictionary<string, IDisposable> held = new(StringComparer.Ordinal);

		/// <summary>The provider the AddIn tree builds. It can build several; they share the state of one.</summary>
		public DecompiledSymbolProvider() : this(shared.Value)
		{
		}

		static readonly Lazy<DecompiledSymbolProvider> shared = new(() => {
			Task.Run(RemoveFormerCache);
			return new DecompiledSymbolProvider(DecompiledCache.DefaultRoot, () => DecompilerOptions.Current, ShowInStatusBarAsync);
		});

		DecompiledSymbolProvider(DecompiledSymbolProvider other)
		{
			(cache, choices, showProgress, sync, inFlight, failures, held) = (other.cache, other.choices, other.showProgress, other.sync, other.inFlight, other.failures, other.held);
		}

		/// <summary>Until 6.0.0-rc9 the debugger had files of its own, up to a gigabyte. An older OpenDevelop that still uses them keeps them.</summary>
		static void RemoveFormerCache()
		{
			try {
				var former = new DirectoryInfo(Path.Combine(SD.PropertyService.ConfigDirectory.ToString(), "cache", "DecompiledSymbols"));
				if (!former.Exists || former.LinkTarget != null)
					return;
				var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
				if (former.EnumerateFiles(".complete*", options).Any(marker => DateTime.UtcNow - marker.LastWriteTimeUtc < TimeSpan.FromDays(7)))
					return;
				foreach (var file in former.EnumerateFiles("*", options))
					file.Attributes = FileAttributes.Normal; // Windows does not delete a read-only file
				former.Delete(recursive: true);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				LoggingService.Warn("Decompiled debugging: could not remove the former cache", ex);
			}
		}

		/// <param name="showProgress">Shows that a module is decompiled, and cancels the source when the user has seen enough.</param>
		public DecompiledSymbolProvider(string cacheRoot, Func<DecompilerChoices> choices, Func<string, CancellationTokenSource, Task<IProgressMonitor?>>? showProgress = null)
		{
			cache = new DecompiledCache(cacheRoot);
			this.choices = choices;
			this.showProgress = showProgress;
		}

		static Task<IProgressMonitor?> ShowInStatusBarAsync(string module, CancellationTokenSource stop) => SD.MainThread.InvokeAsync<IProgressMonitor?>(() => {
			var monitor = SD.StatusBar.CreateCancellableProgressMonitor(stop);
			monitor.TaskName = StringParser.Parse("${res:AssemblyProjects.Decompiling}", new StringTagPair("Name", module));
			return monitor;
		});

		/// <summary>The window may be busy: nothing waits for it, so that it can never keep the symbols from the debugger.</summary>
		static async Task HideAsync(Task<IProgressMonitor?> shown)
		{
			try {
				(await shown.ConfigureAwait(false))?.Dispose();
			} catch (Exception ex) {
				LoggingService.Warn("Decompiled debugging: could not show the progress", ex);
			}
		}

		public bool IsEnabled => DecompilerOptions.DecompileWhileDebugging;

		/// <remarks>
		/// The generation is shared by everyone who asks for the same module and is not cancelled by one of them: <paramref name="cancellationToken"/>
		/// only ends this caller's wait; the next request finds the result. The user can stop it for all, in the status bar.
		/// </remarks>
		public Task<string?> GetSymbolsAsync(string assemblyPath, Guid mvid, IProgress<string>? progress, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(assemblyPath) || !File.Exists(assemblyPath))
				return Task.FromResult<string?>(null);
			return Task.Run(() => {
				// The assembly may be open, from another place and with settings that were changed since: then the files are those in its tabs.
				var (file, used, pdb) = FindOpen(assemblyPath) ?? (assemblyPath, choices(), null);
				return GetAsync(file, used, pdb, progress);
			}).WaitAsync(cancellationToken);
		}

		public async Task<(Guid Mvid, string PdbPath)?> GetSymbolsOfSourceAsync(string sourcePath, IProgress<string>? progress, CancellationToken cancellationToken)
		{
			if (cache.FindOrigin(sourcePath) is not { } origin)
				return null;
			string expected = Path.Combine(origin.Folder, PdbName);
			if (!File.Exists(expected)) {
				if (!File.Exists(origin.AssemblyFile) || DecompilerChoices.FromFingerprint(origin.Settings) is not { } used)
					return null;
				string? pdb = await Task.Run(() => GetAsync(origin.AssemblyFile, used, origin.PdbFile, progress)).WaitAsync(cancellationToken).ConfigureAwait(false);
				// Another folder: the assembly was built again, and the file is of the old one.
				if (!string.Equals(pdb, expected, StringComparison.OrdinalIgnoreCase))
					return null;
			}
			Hold(origin.Folder);
			return (origin.ModuleVersionId, expected);
		}

		static (string AssemblyFile, DecompilerChoices Choices, string? PdbFile)? FindOpen(string assemblyPath)
		{
			foreach (var project in ReadOnlyProjects.Items) {
				if (project.DecompiledFrom is not { } from || !HasSameContent(from.AssemblyFile, assemblyPath))
					continue;
				var origin = new DecompiledCache(Path.GetDirectoryName(project.Folder)!).FindOrigin(Path.Combine(project.Folder, "file"));
				if (origin != null && DecompilerChoices.FromFingerprint(origin.Settings) is { } used)
					return (from.AssemblyFile, used, origin.PdbFile);
			}
			return null;
		}

		static bool HasSameContent(string file, string other)
		{
			try {
				if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(other), StringComparison.Ordinal))
					return File.Exists(file);
				return new FileInfo(file) is { Exists: true } info && info.Length == new FileInfo(other).Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(other));
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return false;
			}
		}

		Task<string?> GetAsync(string assemblyFile, DecompilerChoices used, string? pdbFile, IProgress<string>? progress)
		{
			var key = (assemblyFile, used.Fingerprint, pdbFile);
			lock (sync) {
				if (failures.TryGetValue(assemblyFile, out int failed) && failed >= MaxAttempts)
					return Task.FromResult<string?>(null);
				if (!inFlight.TryGetValue(key, out var task)) {
					inFlight[key] = task = Task.Run(async () => {
						try {
							return await GenerateAsync(assemblyFile, used, pdbFile, progress).ConfigureAwait(false);
						} finally {
							lock (sync)
								inFlight.Remove(key);
						}
					});
				}
				return task;
			}
		}

		async Task<string?> GenerateAsync(string assemblyFile, DecompilerChoices used, string? pdbFile, IProgress<string>? progress)
		{
			string name = Path.GetFileName(assemblyFile);
			// Not disposed: the button in the status bar may still reach it.
			var stop = new CancellationTokenSource();
			Task<IProgressMonitor?>? shown = null;
			try {
				string pdb;
				using (var assembly = new DecompiledAssembly(assemblyFile, cache, choices: used, pdbFile: pdbFile)) {
					pdb = Path.Combine(assembly.Folder, PdbName);
					Hold(assembly.Folder);
					if (File.Exists(pdb))
						return pdb;
					// The PDB must carry the id of the PE's CodeView entry; without one no debugger would accept it. Decided before anything is decompiled.
					if (!assembly.Read(DecompiledPdbWriter.HasCodeViewDebugDirectoryEntry)) {
						lock (sync)
							failures[assemblyFile] = MaxAttempts;
						progress?.Report(name + " has no debug directory entry, so no symbols can be generated for it.");
						return null;
					}
					var watch = Stopwatch.StartNew();
					progress?.Report("Decompiling " + name + " for debugging...");
					var writer = new DecompiledPdbWriter();
					int missing = 0, done = 0;
					shown = showProgress?.Invoke(name, stop);
					await Parallel.ForEachAsync(assembly.Files, stop.Token, async (file, _) => {
						if (shown is { IsCompletedSuccessfully: true, Result: { } monitor })
							monitor.Progress = (double)Interlocked.Increment(ref done) / assembly.Files.Count;
						else
							Interlocked.Increment(ref done);
						try {
							if (await assembly.DecompileTreeAsync(file).ConfigureAwait(false) is { } tree) {
								writer.Add(tree);
								return;
							}
							LoggingService.Warn("Decompiled debugging: " + assembly.FullPath(file) + " has another text than the decompiler gives now");
						} catch (Exception ex) when (ex is not IOException and not UnauthorizedAccessException) {
							// One type the decompiler cannot do is no reason to have no symbols for the others.
							LoggingService.Warn("Decompiled debugging: could not decompile " + file.RelativePath + " of " + assemblyFile, ex);
						}
						Interlocked.Increment(ref missing);
					}).ConfigureAwait(false);
					Publish(assembly, writer, pdb);
					progress?.Report("Decompiled " + name + " in " + watch.Elapsed.TotalSeconds.ToString("F1") + " s" + (missing > 0 ? ", without " + missing + " of " + assembly.Files.Count + " files." : "."));
				}
				cache.Trim(DecompiledCache.DefaultLimit);
				return pdb;
			} catch (OperationCanceledException) when (stop.IsCancellationRequested) {
				// No failure: when the program is debugged again, so is the module decompiled.
				progress?.Report("Decompiling " + name + " was canceled. Its code is not available until you start debugging again.");
				return null;
			} catch (Exception ex) {
				int attempts;
				lock (sync) {
					failures.TryGetValue(assemblyFile, out attempts);
					failures[assemblyFile] = ++attempts;
				}
				LoggingService.Warn("Decompiled debugging: could not generate symbols for " + assemblyFile, ex);
				progress?.Report("Could not decompile " + name + " for debugging (attempt " + attempts + " of " + MaxAttempts + "): " + ex.Message);
				return null;
			} finally {
				if (shown != null)
					_ = HideAsync(shown);
			}
		}

		/// <summary>The PDB appears when it is whole. Another OpenDevelop that was faster wrote the same.</summary>
		static void Publish(DecompiledAssembly assembly, DecompiledPdbWriter writer, string pdb)
		{
			string temporary = pdb + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try {
				using (var stream = new FileStream(temporary, FileMode.CreateNew))
					assembly.Read(module => { writer.Write(module, stream); return true; });
				try {
					File.Move(temporary, pdb);
				} catch (IOException) when (File.Exists(pdb)) { }
			} finally {
				DecompiledCache.DeleteFile(temporary);
			}
		}

		void Hold(string folder)
		{
			lock (sync) {
				if (!held.ContainsKey(folder))
					held.Add(folder, DecompiledCache.Hold(folder));
			}
		}
	}
}
