using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using ICSharpCode.WpfDesign.XamlDom;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary>
	/// Child-side type finder (Phase 1 slice, see wpf-designer.md's Phase 1 progress notes).
	/// Modeled on the former in-process WpfDesign.AddIn MyTypeFinder (removed: the IDE must not
	/// load project assemblies), but driven purely by
	/// snapshot-carried paths - no OpenedFile/SD.ProjectService/IDE project-system dependency,
	/// since none of that exists in this child. Loading target assemblies here (not in
	/// OpenDevelop) is the whole point of this slice.
	/// </summary>
	sealed class SurfaceTypeFinder : XamlTypeFinder
	{
		readonly string projectAssemblyPath;
		readonly IReadOnlyList<string> referencedAssemblyPaths;
		readonly IReadOnlySet<string>? runtimeAssemblies;
		Assembly? projectAssembly;
		/// <summary>Only while the references are loaded, and only for the trace.</summary>
		StepTimes? times = StartTrace.IsOn ? new StepTimes() : null;

		/// <summary>The project's own loaded assembly (null if <c>projectAssemblyPath</c> was
		/// empty or failed to load) - lets a caller reflect it for design-time conventions such
		/// as enumerating embedded <c>themes/*.xaml</c> resources without its own separate load.</summary>
		public Assembly? ProjectAssembly => projectAssembly;

		/// <param name="runtimeAssemblies">The names of the assemblies that only the runtime itself may load, see
		/// WpfSurfaceHostOptions.RuntimeAssemblies; null on a platform without such a rule.</param>
		public SurfaceTypeFinder(string projectAssemblyPath, IReadOnlyList<string> referencedAssemblyPaths, IReadOnlySet<string>? runtimeAssemblies = null)
		{
			this.runtimeAssemblies = runtimeAssemblies;
			this.projectAssemblyPath = projectAssemblyPath;
			this.referencedAssemblyPaths = referencedAssemblyPaths;
			ImportFrom(CreateWpfTypeFinder());
			if (RuntimeHasWindowsFormsHost)
				RegisterAssembly(Assembly.Load("WindowsFormsIntegration"));
			StartTrace.Write("types of WPF registered");

			foreach (var path in referencedAssemblyPaths)
			{
				if (string.IsNullOrEmpty(path) || !File.Exists(path))
					continue;
				try
				{
					var reference = LoadReference(path);
					Timed("register", path, () => { RegisterAssembly(reference); return true; });
					StartWindowsForms(reference);
				}
				catch (Exception)
				{
					// Best-effort preload, as the in-process type finder did: a bad reference here
					// just means that reference's types won't resolve, not a fatal load error.
				}
			}

			if (!string.IsNullOrEmpty(projectAssemblyPath) && File.Exists(projectAssemblyPath))
			{
				if (RuntimeAssemblyName(projectAssemblyPath) is { } taken)
					throw new InvalidOperationException($"The project's assembly is called '{taken}', like one that the designer itself uses here. Give the project another AssemblyName.");
				try
				{
					projectAssembly = LoadWithoutLocking(projectAssemblyPath);
					RegisterAssembly(projectAssembly);
				}
				catch (Exception e)
				{
					projectAssembly = null;
					Console.Error.WriteLine($"design-host: could not load project assembly '{projectAssemblyPath}': {e.GetBaseException().Message}");
				}
			}
			if (times != null)
				StartTrace.Write($"{referencedAssemblyPaths.Count} references and the project: {times}");
			times = null;
		}

		T Timed<T>(string step, string path, Func<T> action) => times is { } running ? running.Measure(step, Path.GetFileName(path), action) : action();

		static readonly HashSet<Assembly> startedWindowsForms = new HashSet<Assembly>();

		/// <summary>The controls of OpenAvalon's Windows Forms can be created only after its platform is registered, which a program does
		/// when it starts. This process does it for the copy that the project brings, so that a page can show a WindowsFormsHost.</summary>
		static void StartWindowsForms(Assembly assembly)
		{
			if (assembly.GetName().Name != "OpenAvalon.WinForms" || !startedWindowsForms.Add(assembly))
				return;
			try
			{
				assembly.GetType("LibreWinForms.ProGPU.ProGpuPlatform", throwOnError: true)!.GetMethod("Register", Type.EmptyTypes)!.Invoke(null, null);
			}
			catch (Exception e)
			{
				// Only the Windows Forms controls of the page are missing then.
				Console.Error.WriteLine("design-host: Windows Forms cannot be shown: " + e.GetBaseException().Message);
			}
		}

		/// <summary>Microsoft's WindowsFormsHost is in the runtime, but no reference names it.</summary>
		static readonly bool RuntimeHasWindowsFormsHost = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string files
			&& files.Split(Path.PathSeparator).Any(file => Path.GetFileName(file).Equals("WindowsFormsIntegration.dll", StringComparison.OrdinalIgnoreCase));

		public override Assembly? LoadAssembly(string name)
		{
			if (string.IsNullOrEmpty(name))
				return projectAssembly;
			// The project's own output is loaded from bytes (LoadWithoutLocking), which the runtime
			// cannot find again by name, so an explicit "clr-namespace:X;assembly=<project>" has to
			// be answered here or it falls through to Assembly.Load and fails.
			if (projectAssembly != null && string.Equals(projectAssembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
				return projectAssembly;

			return FindReference(name) ?? base.LoadAssembly(name);
		}

		/// <summary>The project's reference of this simple name, or null.</summary>
		Assembly? FindReference(string name)
		{
			var path = referencedAssemblyPaths.FirstOrDefault(candidate =>
				!string.IsNullOrEmpty(candidate) &&
				string.Equals(Path.GetFileNameWithoutExtension(candidate), name, StringComparison.OrdinalIgnoreCase));
			if (path == null || !File.Exists(path))
				return null;
			try
			{
				return LoadReference(path);
			}
			catch (Exception)
			{
				return null;
			}
		}

		/// <summary>The finder that an assembly was last loaded for. One process has the documents of several projects.</summary>
		static readonly ConcurrentDictionary<Assembly, SurfaceTypeFinder> loadedFor = new ConcurrentDictionary<Assembly, SurfaceTypeFinder>();

		/// <summary>An assembly loaded from bytes has no folder in which the runtime could look for what it uses itself, so a control whose
		/// base class or field is in a second library failed with "Could not load file or assembly", although the project refers to both.</summary>
		static SurfaceTypeFinder()
			=> AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
				if (e.RequestingAssembly is not { } user || !loadedFor.TryGetValue(user, out var finder) || new AssemblyName(e.Name).Name is not { Length: > 0 } name)
					return null;
				return finder.projectAssembly?.GetName().Name == name ? finder.projectAssembly : finder.FindReference(name);
			};

		/// <summary>An application-relative pack URI that names no assembly
		/// (<c>pack://application:,,,/Assets/x.png</c>) resolves against
		/// Application.ResourceAssembly - this child host, not the designed project - so name the
		/// project assembly explicitly. Done here, on the converted value, rather than by rewriting
		/// the page text: the text is the document model and is saved back to the user's file.</summary>
		public override Uri ConvertUriToLocalUri(Uri uri)
		{
			const string prefix = "pack://application:,,,/";
			var text = uri.OriginalString;
			if (projectAssembly == null
				|| !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
				|| text.IndexOf(";component/", StringComparison.OrdinalIgnoreCase) >= 0)
				return uri;
			return new Uri(prefix + projectAssembly.GetName().Name + ";component/" + text.Substring(prefix.Length), UriKind.Absolute);
		}

		/// <summary>The designed page and its project, empty when unknown: what the address of an image is relative to.</summary>
		public string PageFileName { get; set; } = "";
		public string ProjectFileName { get; set; } = "";

		/// <summary>"picture.png" is relative to the page and "/picture.png" to the project, while the designed text has no address of
		/// its own in this process. The file itself is preferred to the resource in the assembly: a picture that was just added shows
		/// before the next build.</summary>
		public override Uri ConvertImageUri(Uri uri)
		{
			var text = uri.OriginalString;
			var fromProject = text.StartsWith('/') && !text.StartsWith("//", StringComparison.Ordinal);
			// Outside Windows "/picture.png" is a full path, too.
			if (PageFileName.Length == 0 || ProjectFileName.Length == 0 || text.Contains(";component/", StringComparison.OrdinalIgnoreCase)
				|| uri.IsAbsoluteUri && !(fromProject && !File.Exists(text)))
				return ConvertUriToLocalUri(uri);
			var projectFolder = Path.GetDirectoryName(ProjectFileName)!;
			var file = Path.GetFullPath(Path.Combine(fromProject ? projectFolder : Path.GetDirectoryName(PageFileName)!, Uri.UnescapeDataString(text.TrimStart('/'))));
			if (File.Exists(file))
				return new Uri(file);
			var inProject = Path.GetRelativePath(projectFolder, file).Replace('\\', '/');
			return projectAssembly == null || inProject.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(inProject)
				? ConvertUriToLocalUri(uri)
				: new Uri("pack://application:,,,/" + projectAssembly.GetName().Name + ";component/" + inProject, UriKind.Absolute);
		}

		public override XamlTypeFinder Clone()
		{
			var copy = new SurfaceTypeFinder(projectAssemblyPath, referencedAssemblyPaths, runtimeAssemblies);
			copy.ImportFrom(this);
			copy.PageFileName = PageFileName;
			copy.ProjectFileName = ProjectFileName;
			return copy;
		}

		Assembly LoadReference(string path)
			=> RuntimeAssemblyName(path) is { } name ? Assembly.Load(new AssemblyName(name)) : LoadWithoutLocking(path);

		/// <summary>The assembly's name when the runtime has one of that name itself, otherwise null. The name of the file is asked
		/// first: Windows checks a new file for viruses when it is opened, and for the copies of WPF in the output of a new project
		/// that took 14 seconds.</summary>
		string? RuntimeAssemblyName(string path)
		{
			if (!WpfAssemblies.IsValueCreated)
				Timed("list WPF's own", "(WPF's own)", () => WpfAssemblies.Value.Count);
			var name = Path.GetFileNameWithoutExtension(path);
			if (IsOfRuntime(name))
				return name;
			name = Timed("name", path, () => AssemblyName.GetAssemblyName(path).Name);
			return name != null && IsOfRuntime(name) ? name : null;

			bool IsOfRuntime(string name) => WpfAssemblies.Value.Contains(name) || runtimeAssemblies?.Contains(name) == true;
		}

		/// <summary>WPF and what it is built on. The output of a project that brings its own WPF has copies of them; loaded a second
		/// time, their types are not the ones that this process works with, and a control's template fails with "Storyboard is not a
		/// valid value for property Storyboard". The assemblies of .NET itself are taken by their file names: to load them all just for
		/// their names took two of the five seconds that the first page needs after a cold start.</summary>
		static readonly Lazy<HashSet<string>> WpfAssemblies = new Lazy<HashSet<string>>(() => {
			var names = new HashSet<string>(DotNetAssemblies(), StringComparer.OrdinalIgnoreCase);
			var open = new Stack<Assembly>();
			open.Push(typeof(System.Windows.FrameworkElement).Assembly);
			while (open.TryPop(out var assembly))
			{
				if (!names.Add(assembly.GetName().Name!))
					continue;
				foreach (var reference in assembly.GetReferencedAssemblies())
				{
					if (names.Contains(reference.Name!))
						continue;
					try
					{
						open.Push(Assembly.Load(reference));
					}
					catch (Exception e) when (e is IOException or BadImageFormatException)
					{
						// Not in this process, so there is nothing to mix it up with.
					}
				}
			}
			// The themes: WPF loads the one it needs by its name, so no reference leads to them.
			if (Path.GetDirectoryName(typeof(System.Windows.FrameworkElement).Assembly.Location) is { Length: > 0 } folder)
				names.UnionWith(Directory.EnumerateFiles(folder, "PresentationFramework.*.dll").Select(file => Path.GetFileNameWithoutExtension(file)!));
			return names;
		});

		/// <summary>The names of the assemblies in the folder of the .NET runtime; none when the runtime has no folder of its own.</summary>
		static IEnumerable<string> DotNetAssemblies()
		{
			var folder = Path.GetDirectoryName(typeof(object).Assembly.Location);
			if (string.IsNullOrEmpty(folder) || folder == Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
				|| AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string files)
				return Array.Empty<string>();
			return files.Split(Path.PathSeparator).Where(file => Path.GetDirectoryName(file) == folder).Select(file => Path.GetFileNameWithoutExtension(file)!);
		}

		// Assembly.LoadFrom keeps the file open for as long as this process lives, and this host is
		// deliberately long-lived: SharedDesignerHostPool reuses it across documents and even across
		// IDE restarts. That left the project's OWN output locked after previewing a page, so the
		// next build of that project died with MSB3027/MSB3021 "The file is locked by: .NET Host",
		// which reads like a stale lock rather than the designer still holding the assembly it was
		// asked to reflect over. Read the bytes and let the handle close instead - the same thing
		// the in-process designer already does (Base/Project/Designer/TypeResolutionService.cs).
		//
		// Assembly.Load(byte[]) does not deduplicate the way LoadFrom does: loading one file twice
		// produces two assemblies whose types do not unify, and Clone() rebuilds a finder from the
		// same paths, so the cache has to be process-wide rather than per-instance. Keying on the
		// file's identity-and-stamp means a rebuilt assembly is picked up as a new load instead of
		// being served stale from the cache.
		static readonly ConcurrentDictionary<string, Assembly> loadedAssemblies =
			new ConcurrentDictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

		Assembly LoadWithoutLocking(string path)
		{
			var info = new FileInfo(path);
			var key = info.FullName + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
			var assembly = loadedAssemblies.GetOrAdd(key, _ => {
				var bytes = Timed("read", path, () => File.ReadAllBytes(info.FullName));
				return Timed("load", path, () => Assembly.Load(bytes));
			});
			loadedFor[assembly] = this;
			return assembly;
		}
	}
}
