using System.Collections.ObjectModel;
using System.ComponentModel;

namespace System.IO;

/// <summary>
/// The data of file events, which a browser's .NET refuses to create, and a watcher that never reports: the launcher registers an
/// IFileWatcherSource for the IDE instead.
/// </summary>
public class FileSystemWatcher : Component, ISupportInitialize
{
	string path = "";

	public FileSystemWatcher() { }
	public FileSystemWatcher(string path) => Path = path;
	public FileSystemWatcher(string path, string filter) : this(path) => Filter = filter;

	public string Path {
		get => path;
		set => path = value.Length == 0 || Directory.Exists(value) ? value : throw new ArgumentException($"The directory name '{value}' does not exist.", nameof(value));
	}

	public string Filter {
		get => Filters.Count == 0 ? "*" : Filters[0];
		set {
			Filters.Clear();
			Filters.Add(value);
		}
	}

	public Collection<string> Filters { get; } = new();
	public bool EnableRaisingEvents { get; set; }
	public bool IncludeSubdirectories { get; set; }
	public int InternalBufferSize { get; set; } = 8192;
	public NotifyFilters NotifyFilter { get; set; } = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName;
	public ISynchronizeInvoke? SynchronizingObject { get; set; }

	public event FileSystemEventHandler? Changed;
	public event FileSystemEventHandler? Created;
	public event FileSystemEventHandler? Deleted;
	public event RenamedEventHandler? Renamed;
	public event ErrorEventHandler? Error;

	public void BeginInit() { }
	public void EndInit() { }

	protected void OnChanged(FileSystemEventArgs e) => Changed?.Invoke(this, e);
	protected void OnCreated(FileSystemEventArgs e) => Created?.Invoke(this, e);
	protected void OnDeleted(FileSystemEventArgs e) => Deleted?.Invoke(this, e);
	protected void OnRenamed(RenamedEventArgs e) => Renamed?.Invoke(this, e);
	protected void OnError(ErrorEventArgs e) => Error?.Invoke(this, e);

	public WaitForChangedResult WaitForChanged(WatcherChangeTypes changeType) => throw NotSupported();
	public WaitForChangedResult WaitForChanged(WatcherChangeTypes changeType, int timeout) => throw NotSupported();
	public WaitForChangedResult WaitForChanged(WatcherChangeTypes changeType, TimeSpan timeout) => throw NotSupported();

	static PlatformNotSupportedException NotSupported() => new("A web page cannot wait for a change of a file.");
}

public class FileSystemEventArgs : EventArgs
{
	public FileSystemEventArgs(WatcherChangeTypes changeType, string directory, string? name)
	{
		ChangeType = changeType;
		Name = name;
		FullPath = Combine(directory, name);
	}

	public WatcherChangeTypes ChangeType { get; }
	public string FullPath { get; }
	public string? Name { get; }

	internal static string Combine(string directory, string? name)
		=> string.IsNullOrEmpty(name) ? directory : System.IO.Path.Combine(directory, name);
}

public class RenamedEventArgs : FileSystemEventArgs
{
	public RenamedEventArgs(WatcherChangeTypes changeType, string directory, string? name, string? oldName) : base(changeType, directory, name)
	{
		OldName = oldName;
		OldFullPath = Combine(directory, oldName);
	}

	public string OldFullPath { get; }
	public string? OldName { get; }
}

/// <summary>Never thrown here, but whoever handles <see cref="FileSystemWatcher.Error"/> asks for it.</summary>
public class InternalBufferOverflowException : SystemException
{
	public InternalBufferOverflowException() { }
	public InternalBufferOverflowException(string? message) : base(message) { }
	public InternalBufferOverflowException(string? message, Exception? inner) : base(message, inner) { }
}

public class ErrorEventArgs(Exception exception) : EventArgs
{
	public virtual Exception GetException() => exception;
}

public delegate void FileSystemEventHandler(object sender, FileSystemEventArgs e);
public delegate void RenamedEventHandler(object sender, RenamedEventArgs e);
public delegate void ErrorEventHandler(object sender, ErrorEventArgs e);

[Flags]
public enum NotifyFilters
{
	FileName = 1,
	DirectoryName = 2,
	Attributes = 4,
	Size = 8,
	LastWrite = 16,
	LastAccess = 32,
	CreationTime = 64,
	Security = 256,
}

[Flags]
public enum WatcherChangeTypes
{
	Created = 1,
	Deleted = 2,
	Changed = 4,
	Renamed = 8,
	All = 15,
}

public struct WaitForChangedResult
{
	public WatcherChangeTypes ChangeType { get; set; }
	public string? Name { get; set; }
	public string? OldName { get; set; }
	public bool TimedOut { get; set; }
}
