#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>The assembly that the files of a <see cref="ReadOnlyProject"/> were decompiled from.</summary>
	/// <param name="DisplayVersion">The version people know it by; show this one.</param>
	/// <param name="AssemblyVersion">The version references name, often an older one.</param>
	public sealed record DecompiledFrom(string Name, string DisplayVersion, Version AssemblyVersion, string AssemblyFile);

	/// <summary>
	/// A project to read, shown beside the open solution: a folder of files something else owns, such as a decompiled assembly. It
	/// is no part of the solution: nothing builds, saves, restores or renames it. Its files get highlighting and navigation from
	/// the language service, but no diagnostics and no fixes.
	/// </summary>
	public sealed class ReadOnlyProject
	{
		/// <param name="folder">The folder that holds the files. No other project's files are below it.</param>
		/// <param name="files">The files' paths relative to <paramref name="folder"/>. They need not exist yet: see <see cref="EnsureFileAsync"/>.</param>
		public ReadOnlyProject(string name, string folder, IReadOnlyList<string> files)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
			Files = files ?? throw new ArgumentNullException(nameof(files));
		}

		public string Name { get; }
		public string Folder { get; }
		public IReadOnlyList<string> Files { get; }

		/// <summary>
		/// Set when the files are decompiled code. Whatever shows them differently (tab, editor, tree, search results) asks for this, through
		/// <see cref="ReadOnlyProjects.Find"/>, and never looks at the path.
		/// </summary>
		public DecompiledFrom? DecompiledFrom { get; init; }

		/// <summary>Writes a file that is to be opened, given its full path, unless it exists. Null when all of them exist.</summary>
		public Func<string, CancellationToken, Task>? EnsureFileAsync { get; init; }

		/// <summary>
		/// What the language service loads; null until the files are there. Set it, then call <see cref="ReadOnlyProjects.NotifyLoaded"/>.
		/// </summary>
		public LanguageServiceProjectSnapshot? Snapshot {
			get => snapshot;
			set {
				if (value != null)
					value.IsReadOnly = true;
				snapshot = value;
			}
		}

		LanguageServiceProjectSnapshot? snapshot;

		public bool Contains(string? fileName)
			=> fileName != null && fileName.Length > Folder.Length + 1 && fileName.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)
				&& (fileName[Folder.Length] == Path.DirectorySeparatorChar || fileName[Folder.Length] == Path.AltDirectorySeparatorChar);
	}

	/// <summary>The <see cref="ReadOnlyProject"/>s that are open. They stay when the solution changes. Thread-safe.</summary>
	public static class ReadOnlyProjects
	{
		static ReadOnlyProject[] items = Array.Empty<ReadOnlyProject>();
		static readonly object sync = new();

		public static IReadOnlyList<ReadOnlyProject> Items => Volatile.Read(ref items);

		/// <summary>A project was opened or closed. Raised on the thread that did it.</summary>
		public static event EventHandler? Changed;
		/// <summary>A project has a <see cref="ReadOnlyProject.Snapshot"/> to load.</summary>
		public static event Action<ReadOnlyProject>? Loaded;
		/// <summary>A project was closed.</summary>
		public static event Action<ReadOnlyProject>? Closed;

		/// <summary>The <see cref="IReadOnlyNodeProvider"/>s have other nodes than before for the same projects.</summary>
		public static event EventHandler? NodesChanged;

		public static void NotifyNodesChanged() => NodesChanged?.Invoke(null, EventArgs.Empty);

		/// <summary>Opens a project; false when one with the same folder is open already.</summary>
		/// <param name="replaced">Open projects that this one takes the place of: they are closed, and nobody sees neither or both.</param>
		public static bool Open(ReadOnlyProject project, IReadOnlyCollection<ReadOnlyProject>? replaced = null)
		{
			ArgumentNullException.ThrowIfNull(project);
			ReadOnlyProject[] closed;
			lock (sync) {
				closed = items.Where(item => replaced?.Contains(item) == true).ToArray();
				var kept = items.Except(closed).ToArray();
				if (kept.Any(item => string.Equals(item.Folder, project.Folder, StringComparison.OrdinalIgnoreCase)))
					return false;
				Volatile.Write(ref items, kept.Append(project).ToArray());
			}
			foreach (var old in closed)
				Closed?.Invoke(old);
			Changed?.Invoke(null, EventArgs.Empty);
			return true;
		}

		public static void NotifyLoaded(ReadOnlyProject project)
		{
			if (project.Snapshot != null && Items.Contains(project))
				Loaded?.Invoke(project);
		}

		public static bool Close(ReadOnlyProject project)
		{
			lock (sync) {
				if (!items.Contains(project))
					return false;
				Volatile.Write(ref items, items.Where(item => item != project).ToArray());
			}
			Closed?.Invoke(project);
			Changed?.Invoke(null, EventArgs.Empty);
			return true;
		}

		/// <summary>The open project the file belongs to, or null.</summary>
		public static ReadOnlyProject? Find(string? fileName)
		{
			foreach (var project in Items)
				if (project.Contains(fileName))
					return project;
			return null;
		}

		/// <summary>
		/// For whatever is about to change the text of a file: true when the file is only there to read, and the status bar has said so. Call it on the
		/// main thread.
		/// </summary>
		public static bool RefuseChange(string? fileName)
		{
			if (Find(fileName) is not { } project)
				return false;
			SD.StatusBar.SetMessage(StringParser.Parse("${res:MainWindow.DecompiledDocument.CannotChange}", new StringTagPair("Name", project.Name)), highlighted: true);
			return true;
		}

		/// <summary>Writes the file if it is one of an open project and not there yet.</summary>
		public static Task EnsureFileAsync(string fileName, CancellationToken cancellationToken)
			=> !File.Exists(fileName) && Find(fileName)?.EnsureFileAsync is { } ensure ? ensure(fileName, cancellationToken) : Task.CompletedTask;
	}
}
