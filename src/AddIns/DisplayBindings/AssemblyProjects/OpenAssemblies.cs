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
using ICSharpCode.SharpDevelop.Editor;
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

		static readonly ConcurrentDictionary<string, string> selectedPdbs = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The PDB the user selected for the assembly in this session, or null.</summary>
		internal static string? SelectedPdb(string assemblyFile) => selectedPdbs.GetValueOrDefault(Path.GetFullPath(assemblyFile));

		/// <summary>Decompiles the assembly again, with the names of local variables from this PDB.</summary>
		internal static Task<Entry> SelectPdbAsync(string assemblyFile, string pdbFile)
		{
			selectedPdbs[Path.GetFullPath(assemblyFile)] = pdbFile;
			return OpenAsync(assemblyFile);
		}

		/// <summary>Opens a NuGet package, with a question when it has several assemblies.</summary>
		internal static async Task OpenPackageAsync(string packageFile, CancellationToken cancellationToken = default)
			=> await OpenPackage.OpenAsync(await extensibility.Task.WaitAsync(cancellationToken).ConfigureAwait(false), cache, packageFile, cancellationToken).ConfigureAwait(false);

		/// <summary>Says that there is no .NET assembly in the file.</summary>
		internal static async Task ShowNoAssembliesAsync(string fileName)
			=> await (await extensibility.Task.ConfigureAwait(false)).Shell().ShowPromptAsync(StringParser.Parse("${res:AssemblyProjects.NoAssemblies}", new StringTagPair("Path", fileName)), PromptOptions.ErrorConfirm, default).ConfigureAwait(false);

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
		/// <param name="show">False for what is open again after a restart: only what the user opens brings the Projects pad to the front.</param>
		internal static async Task<Entry> OpenAsync(string assemblyFile, bool remember = false, bool show = true)
		{
			var entry = await OpenAsync(await Task.Run(() => new DecompiledAssembly(assemblyFile, cache, choices: DecompilerOptions.Current, pdbFile: SelectedPdb(assemblyFile))).ConfigureAwait(false), remember).ConfigureAwait(false);
			if (remember) {
				entry.Remember = true;
				remembered.Value.Save(FilesToRemember());
				if (show)
					await ShowProjectsPadAsync().ConfigureAwait(false);
			}
			return entry;
		}

		/// <summary>In the order of the Projects pad.</summary>
		static IEnumerable<string> FilesToRemember()
			=> ReadOnlyProjects.Items.Where(IsRemembered).Select(project => project.DecompiledFrom!.AssemblyFile);

		/// <summary>Whether the user opened the project, so that it is open again after a restart.</summary>
		internal static bool IsRemembered(ReadOnlyProject project)
			=> entries.TryGetValue(project.Folder, out var entry) ? entry.Remember : IsModule(project);

		/// <summary>A file that ILSpy reads although it is no assembly. It has no C# files: its project shows only ILSpy's nodes.</summary>
		static bool IsModule(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".pdb" or ".wasm";
		static bool IsModule(ReadOnlyProject project) => project.DecompiledFrom?.AssemblyFile == project.Folder;

		internal static async Task OpenModuleAsync(string fileName, bool remember = false, ReadOnlyProject? replaced = null)
		{
			fileName = Path.GetFullPath(fileName);
			ReadOnlyProjects.Open(new ReadOnlyProject(Path.GetFileName(fileName), fileName, Array.Empty<string>()) {
				DecompiledFrom = new DecompiledFrom(Path.GetFileName(fileName), "", new Version(0, 0), fileName),
			}, replaced == null ? null : [replaced]);
			if (remember) {
				await Task.Run(() => remembered.Value.Save(FilesToRemember())).ConfigureAwait(false);
				await ShowProjectsPadAsync().ConfigureAwait(false);
			}
		}

		/// <summary>What the user opened is to be seen, also when the pad is closed or behind another one.</summary>
		static Task ShowProjectsPadAsync()
			=> SD.MainThread.InvokeAsync(() => SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Services.ProjectBrowserPad")?.BringPadToFront());

		/// <summary>Closes a project of the Projects pad, whichever kind it is.</summary>
		internal static async Task CloseAsync(ReadOnlyProject project)
		{
			if (entries.TryGetValue(project.Folder, out var entry))
				await CloseAsync(entry).ConfigureAwait(false);
			else if (IsModule(project) && ReadOnlyProjects.Close(project))
				remembered.Value.Save(FilesToRemember());
		}

		/// <summary>Reads the open files again. One that is still the same stays as it is.</summary>
		internal static async Task ReloadAsync()
		{
			foreach (var project in ReadOnlyProjects.Items)
				await ReloadAsync(project).ConfigureAwait(false);
		}

		internal static async Task ReloadAsync(ReadOnlyProject project)
		{
			if (entries.TryGetValue(project.Folder, out var entry)) {
				if (await Task.Run(() => IsAssembly(entry.Assembly.AssemblyFile)).ConfigureAwait(false))
					await OpenAsync(entry.Assembly.AssemblyFile, entry.Remember, show: false).ConfigureAwait(false);
			} else if (IsModule(project) && File.Exists(project.Folder)) {
				await OpenModuleAsync(project.Folder, replaced: project).ConfigureAwait(false);
			}
		}

		static bool reloadIsPending;
		static Task reloading = Task.CompletedTask;

		/// <summary>
		/// Decompiles the open assemblies again after the options changed, once for all switches of an options page. Not while debugging: the debugger's
		/// symbols name the files as they are. Main thread only.
		/// </summary>
		internal static void ReloadWithNewOptions()
		{
			if (reloadIsPending)
				return;
			reloadIsPending = true;
			if (SD.Debugger.IsDebuggerLoaded && SD.Debugger.IsDebugging)
				SD.Debugger.DebugStopped += ReloadOnceStopped;
			else
				Reload();

			static void ReloadOnceStopped(object? sender, EventArgs e)
			{
				SD.Debugger.DebugStopped -= ReloadOnceStopped;
				Reload();
			}

			// Later, when all switches are set. One after the other, so that the last options win.
			static void Reload() => SD.MainThread.InvokeAsyncAndForget(() => {
				reloadIsPending = false;
				reloading = ReloadAfterAsync(reloading);
			}, System.Windows.Threading.DispatcherPriority.Background);

			static async Task ReloadAfterAsync(Task before)
			{
				await before.ConfigureAwait(false); // never fails
				try {
					await ReloadAsync().ConfigureAwait(false);
				} catch (Exception ex) {
					LoggingService.Error("Could not decompile the open assemblies with the new options", ex);
				}
			}
		}

		/// <summary>Closes all assemblies but these, before another list of them is opened.</summary>
		internal static async Task CloseOthersAsync(IReadOnlyList<string> files)
		{
			// Stops what still opens the assemblies of the list before.
			Interlocked.Increment(ref restoring);
			foreach (var project in ReadOnlyProjects.Items)
				if (project.DecompiledFrom?.AssemblyFile is { } file && !files.Contains(file, StringComparer.OrdinalIgnoreCase))
					await CloseAsync(project).ConfigureAwait(false);
		}

		/// <summary>Opens the assemblies of a list, one after the other.</summary>
		internal static Task OpenListAsync(IReadOnlyList<string> files) => RestoreAsync(remembered.Value.Replace(files));

		/// <summary>Opens the assemblies of the last session again.</summary>
		internal static Task RestoreAsync() => RestoreAsync(remembered.Value.Restore());

		static int restoring;

		/// <summary>One after the other. One that is gone is forgotten.</summary>
		static async Task RestoreAsync(IReadOnlyList<string> files)
		{
			int mine = Interlocked.Increment(ref restoring);
			foreach (string file in files) {
				if (mine != Volatile.Read(ref restoring))
					return;
				Entry? entry = null;
				try {
					if (File.Exists(file) && (IsModule(file) || await Task.Run(() => !IsAssembly(file) && SingleFileApp.IsBundle(file)).ConfigureAwait(false)))
						await OpenModuleAsync(file).ConfigureAwait(false);
					else if (await Task.Run(() => IsAssembly(file)).ConfigureAwait(false))
						entry = await OpenAsync(file, remember: true, show: false).ConfigureAwait(false);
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
				var found = new DecompiledAssembly(origin.AssemblyFile, cache, choices: choices, pdbFile: origin.PdbFile);
				if (string.Equals(found.Folder, origin.Folder, StringComparison.OrdinalIgnoreCase) && !Items.Any(open => string.Equals(open.Assembly.AssemblyFile, found.AssemblyFile, StringComparison.OrdinalIgnoreCase)))
					return found;
				found.Dispose();
				return null;
			}).ConfigureAwait(false);
			if (assembly != null)
				await OpenAsync(assembly).ConfigureAwait(false);
		}

		static async Task<Entry> OpenAsync(DecompiledAssembly assembly, bool remember = false)
		{
			var entry = new Entry {
				Assembly = assembly,
				Remember = remember,
				Project = new ReadOnlyProject(FileHeader.ProjectName(assembly.AssemblyFile, assembly.Name, assembly.DisplayVersion), assembly.Folder, assembly.Files.Select(file => file.RelativePath).ToArray()) {
					DecompiledFrom = new DecompiledFrom(assembly.Name, assembly.DisplayVersion, assembly.Version, assembly.AssemblyFile),
					EnsureFileAsync = (path, token) => assembly.FindFile(path) is { } file ? assembly.EnsureFileAsync(file, token) : Task.CompletedTask,
				},
			};
			var replaced = new List<Entry>();
			await changing.WaitAsync().ConfigureAwait(false);
			try {
				if (entries.TryGetValue(assembly.Folder, out var open)) {
					assembly.Dispose();
					return open;
				}
				foreach (var old in entries.Values.Where(old => string.Equals(old.Assembly.AssemblyFile, assembly.AssemblyFile, StringComparison.OrdinalIgnoreCase))) {
					entry.Remember |= old.Remember;
					entries.TryRemove(old.Assembly.Folder, out _);
					old.Closing.Cancel();
					replaced.Add(old);
				}
				entries[assembly.Folder] = entry;
				ReadOnlyProjects.Open(entry.Project, replaced.Select(old => old.Project).ToArray());
				replaced.ForEach(Release);
			} finally {
				changing.Release();
			}
			entry.Decompiling = Task.Run(() => DecompileAsync(entry));
			foreach (var old in replaced)
				await SD.MainThread.InvokeAsync(() => MoveTabsAsync(old.Project, entry)).Unwrap().ConfigureAwait(false);
			return entry;
		}

		/// <summary>Shows in the tabs of a replaced project the same files of the new one. A file that it does not have stays open as it is.</summary>
		static async Task MoveTabsAsync(ReadOnlyProject old, Entry entry)
		{
			foreach (var view in SD.Workbench.ViewContentCollection.Where(view => old.Contains(view.PrimaryFileName)).ToArray()) {
				string path = Path.Combine(entry.Project.Folder, Path.GetRelativePath(old.Folder, view.PrimaryFileName));
				if (entry.Assembly.FindFile(path) is not { } file)
					continue;
				try {
					await entry.Assembly.EnsureFileAsync(file, entry.Closing.Token);
				} catch (Exception ex) {
					// Closed or replaced again meanwhile, or a type the decompiler cannot do.
					LoggingService.Info("Could not show " + path + " again: " + ex.Message);
					continue;
				}
				if (view.WorkbenchWindow is not { } window)
					continue; // closed meanwhile
				// The other options move the lines only a little.
				var caret = view.GetService<ITextEditor>()?.Caret.Location;
				var shown = SD.FileService.OpenFile(FileName.Create(path), switchToOpenedView: SD.Workbench.ActiveViewContent == view);
				if (shown == null)
					continue;
				if (caret is { } location && shown.GetService<ITextEditor>() is { } editor)
					editor.JumpTo(Math.Min(location.Line, editor.Document.LineCount), location.Column);
				window.CloseWindow(force: true);
			}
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

		/// <summary>The full path of the file with a top-level type of an open assembly, whether it is decompiled yet or not. Null when the assembly is not open or the type not shown.</summary>
		internal static string? FileOfType(string assemblyFile, TypeDefinitionHandle type)
			=> entries.Values.FirstOrDefault(entry => string.Equals(entry.Assembly.AssemblyFile, assemblyFile, StringComparison.OrdinalIgnoreCase))?.Assembly is { } assembly
				&& assembly.FindFile(type) is { } file ? assembly.FullPath(file) : null;

		static async Task DecompileAsync(Entry entry)
		{
			var assembly = entry.Assembly;
			var watch = System.Diagnostics.Stopwatch.StartNew();
			try {
				// Only as long as it decompiles: what comes after it can take seconds, and says nothing to the user.
				using (var reporter = await (await extensibility.Task.WaitAsync(entry.Closing.Token)).Shell().StartProgressReportingAsync(StringParser.Parse("${res:AssemblyProjects.Decompiling}", new StringTagPair("Name", assembly.Name)), new ProgressReporterOptions(isWorkCancellable: true), entry.Closing.Token)) {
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
				}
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

		internal static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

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
			Release(entry);
			return true;
		}

		static void Release(Entry closed)
		{
			closed.Assembly.Dispose();
			ReturnMemoryAsync(closed).FireAndForget();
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
