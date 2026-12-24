#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The assemblies open as projects, and the background work of each.</summary>
	static class OpenAssemblies
	{
		internal sealed class Entry
		{
			public required DecompiledAssembly Assembly { get; init; }
			public required ReadOnlyProject Project { get; init; }
			public CancellationTokenSource Closing { get; } = new();
			public Task Decompiling { get; set; } = Task.CompletedTask;
			public DecompileProgress Progress { get; set; }
			public IReadOnlyDictionary<string, string> Failures { get; set; } = new Dictionary<string, string>();
			public TimeSpan Elapsed { get; set; }
			/// <summary>The user opened it, so it is open again after a restart.</summary>
			public bool Remember { get; set; }
		}

		static readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
		/// <summary>Held while an assembly is added, loaded or removed, so that none of them sees another half done.</summary>
		static readonly SemaphoreSlim changing = new(1, 1);
		static readonly DecompiledCache cache = new(DecompiledCache.DefaultRoot);
		static readonly Lazy<RememberedAssemblies> remembered = new(() => new RememberedAssemblies(SD.PropertyService.NestedProperties("OpenDevelop.AssemblyProjects")));

		static readonly TaskCompletionSource<OpenDevelopExtensibility> extensibility = new(TaskCreationOptions.RunContinuationsAsynchronously);
		/// <summary>There once the extension has started. A file named on the command line can be opened before.</summary>
		internal static void SetExtensibility(OpenDevelopExtensibility value) => extensibility.TrySetResult(value);
		internal static IReadOnlyCollection<Entry> Items => entries.Values.ToArray();

		/// <summary>Opens a NuGet package, with a question when it has several assemblies.</summary>
		internal static async Task OpenPackageAsync(string packageFile, CancellationToken cancellationToken = default)
			=> await OpenPackage.OpenAsync(await extensibility.Task.WaitAsync(cancellationToken).ConfigureAwait(false), cache, packageFile, cancellationToken).ConfigureAwait(false);

		internal static bool IsAssembly(string fileName)
		{
			try {
				using var stream = File.OpenRead(fileName);
				using var reader = new PEReader(stream);
				return reader.HasMetadata && reader.GetMetadataReader().IsAssembly;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException) {
				return false;
			}
		}

		/// <summary>
		/// Shows the assembly in the Projects pad and starts decompiling it in the background. When the file is open already, but was built again or
		/// decompiled with other settings, the new one takes its place.
		/// </summary>
		/// <param name="remember">The user asked for this assembly, not only for a place in it: it is open again after a restart.</param>
		internal static async Task<Entry> OpenAsync(string assemblyFile, bool remember = false)
		{
			var entry = await OpenAsync(await Task.Run(() => new DecompiledAssembly(assemblyFile, cache, choices: DecompilerOptions.Current)).ConfigureAwait(false)).ConfigureAwait(false);
			if (remember && !entry.Remember) {
				entry.Remember = true;
				remembered.Value.Save(FilesToRemember());
			}
			return entry;
		}

		/// <summary>In the order of the Projects pad.</summary>
		static IEnumerable<string> FilesToRemember()
			=> ReadOnlyProjects.Items.Select(project => entries.TryGetValue(project.Folder, out var entry) && entry.Remember ? entry.Assembly.AssemblyFile : null).OfType<string>();

		/// <summary>Opens the assemblies of the last session again, one after the other. One that is gone is forgotten.</summary>
		internal static async Task RestoreAsync()
		{
			foreach (string file in remembered.Value.Restore()) {
				Entry? entry = null;
				try {
					if (await Task.Run(() => IsAssembly(file)).ConfigureAwait(false))
						entry = await OpenAsync(file, remember: true).ConfigureAwait(false);
				} catch (Exception ex) {
					LoggingService.Warn("Could not open " + file + " again", ex);
				}
				// Before the wait: the user may close it while it is decompiled.
				remembered.Value.Done(file, FilesToRemember());
				if (entry != null)
					await entry.Decompiling.ConfigureAwait(false); // never fails
			}
		}

		/// <summary>
		/// Opens the assembly that a decompiled file belongs to, with the settings it was decompiled with. For a file shown without its assembly: one the debugger
		/// stopped in, one of an earlier session, one with a breakpoint or bookmark. Nothing happens for any other file, or when the assembly was built
		/// again or is open with other settings.
		/// </summary>
		internal static async Task OpenAssemblyOfAsync(string fileName)
		{
			if (ReadOnlyProjects.Find(fileName) != null)
				return;
			var assembly = await Task.Run(() => {
				if (cache.FindOrigin(fileName) is not { } origin || !IsAssembly(origin.AssemblyFile) || DecompilerChoices.FromFingerprint(origin.Settings) is not { } choices)
					return null;
				var found = new DecompiledAssembly(origin.AssemblyFile, cache, choices: choices);
				if (string.Equals(found.Folder, origin.Folder, StringComparison.OrdinalIgnoreCase) && !Items.Any(open => string.Equals(open.Assembly.AssemblyFile, found.AssemblyFile, StringComparison.OrdinalIgnoreCase)))
					return found;
				found.Dispose();
				return null;
			}).ConfigureAwait(false);
			if (assembly != null)
				await OpenAsync(assembly).ConfigureAwait(false);
		}

		static async Task<Entry> OpenAsync(DecompiledAssembly assembly)
		{
			var entry = new Entry {
				Assembly = assembly,
				Project = new ReadOnlyProject(assembly.Name + " " + assembly.DisplayVersion, assembly.Folder, assembly.Files.Select(file => file.RelativePath).ToArray()) {
					DecompiledFrom = new DecompiledFrom(assembly.Name, assembly.DisplayVersion, assembly.Version, assembly.AssemblyFile),
					EnsureFileAsync = (path, token) => assembly.FindFile(path) is { } file ? assembly.EnsureFileAsync(file, token) : Task.CompletedTask,
				},
			};
			await changing.WaitAsync().ConfigureAwait(false);
			try {
				if (entries.TryGetValue(assembly.Folder, out var open)) {
					assembly.Dispose();
					return open;
				}
				foreach (var old in entries.Values.Where(old => string.Equals(old.Assembly.AssemblyFile, assembly.AssemblyFile, StringComparison.OrdinalIgnoreCase))) {
					entry.Remember |= old.Remember;
					Remove(old);
				}
				entries[assembly.Folder] = entry;
				ReadOnlyProjects.Open(entry.Project);
			} finally {
				changing.Release();
			}
			entry.Decompiling = Task.Run(() => DecompileAsync(entry));
			return entry;
		}

		/// <summary>
		/// Shows a type or member of an assembly by its metadata token, or the statement of a method at an IL offset. The assembly is opened if it
		/// is not yet; the file is decompiled now, without waiting for the rest. False when the token names nothing with source.
		/// </summary>
		internal static async Task<bool> NavigateToAsync(string assemblyFile, int metadataToken, int? ilOffset = null, CancellationToken cancellationToken = default)
		{
			var entry = await OpenAsync(assemblyFile).ConfigureAwait(false);
			if (await entry.Assembly.FindPositionAsync(metadataToken, ilOffset, cancellationToken).ConfigureAwait(false) is not { } position)
				return false;
			return await SD.MainThread.InvokeAsync(() => SD.FileService.JumpToFilePosition(FileName.Create(position.FileName), position.Line, position.Column) != null);
		}

		static async Task DecompileAsync(Entry entry)
		{
			var assembly = entry.Assembly;
			var watch = System.Diagnostics.Stopwatch.StartNew();
			try {
				using var reporter = await (await extensibility.Task.WaitAsync(entry.Closing.Token)).Shell().StartProgressReportingAsync(StringParser.Parse("${res:AssemblyProjects.Decompiling}", new StringTagPair("Name", assembly.Name)), new ProgressReporterOptions(isWorkCancellable: true), entry.Closing.Token);
				using var linked = CancellationTokenSource.CreateLinkedTokenSource(entry.Closing.Token, reporter.CancellationToken);
				int percent = -1;
				// Not Progress<T>: that posts every one of the thousands of reports to the thread pool, in any order.
				var progress = new ProgressSink(value => {
					entry.Progress = value;
					int now = (int)(100L * value.Done / Math.Max(1, value.Total));
					if (Interlocked.Exchange(ref percent, now) != now)
						reporter.Report(new ProgressStatus(now, $"{value.Done} / {value.Total}"));
				});
				entry.Failures = await assembly.DecompileAllAsync(Threads, progress, linked.Token);
				foreach (var (file, message) in entry.Failures)
					LoggingService.Warn($"Could not decompile {file} of {assembly.AssemblyFile}: {message}");
				await LoadAsync(entry);
				entry.Elapsed = watch.Elapsed;
				LoggingService.Info($"Decompiled {assembly.Name} {assembly.Version}: {assembly.Files.Count} files in {watch.ElapsedMilliseconds} ms, {entry.Failures.Count} failed.");
				cache.Trim(DecompiledCache.DefaultLimit);
			} catch (OperationCanceledException) {
				// Canceled or closed: a file is still decompiled when it is opened.
			} catch (Exception ex) {
				LoggingService.Error("Could not decompile " + assembly.AssemblyFile, ex);
			}
		}

		static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

		static async Task LoadAsync(Entry entry)
		{
			var assembly = entry.Assembly;
			// Only text to parse and references to read: no analyzers, generators, additional files or configuration, whatever the assembly holds.
			entry.Project.Snapshot = new LanguageServiceProjectSnapshot(assembly.ProjectFile, "C#",
				assembly.Files.Select(assembly.FullPath).Where(File.Exists).ToArray(), assembly.ResolveReferences(), Array.Empty<string>(), Array.Empty<string>(),
				assembly.LanguageVersionText, "annotations");
			await changing.WaitAsync(entry.Closing.Token);
			try {
				ReadOnlyProjects.NotifyLoaded(entry.Project);
			} finally {
				changing.Release();
			}
		}

		internal static async Task<bool> CloseAsync(Entry entry)
		{
			await changing.WaitAsync().ConfigureAwait(false);
			try {
				if (!Remove(entry))
					return false;
				remembered.Value.Save(FilesToRemember());
				return true;
			} finally {
				changing.Release();
			}
		}

		/// <summary>Call it while holding <see cref="changing"/>.</summary>
		static bool Remove(Entry entry)
		{
			if (!entries.TryRemove(entry.Assembly.Folder, out _))
				return false;
			entry.Closing.Cancel();
			ReadOnlyProjects.Close(entry.Project);
			entry.Assembly.Dispose();
			ReturnMemoryAsync(entry).FireAndForget();
			return true;
		}

		/// <summary>
		/// A large assembly takes hundreds of megabytes while it is decompiled. The runtime keeps them for later when nobody asks for them back, and
		/// an IDE that is idle afterwards never collects.
		/// </summary>
		static async Task ReturnMemoryAsync(Entry entry)
		{
			await entry.Decompiling.ConfigureAwait(false); // never fails
			await entry.Assembly.Released.ConfigureAwait(false);
			await Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true)).ConfigureAwait(false);
		}

		sealed class ProgressSink(Action<DecompileProgress> report) : IProgress<DecompileProgress>
		{
			public void Report(DecompileProgress value) => report(value);
		}
	}
}
