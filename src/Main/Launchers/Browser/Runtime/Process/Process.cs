using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace System.Diagnostics;

/// <summary>
/// A page has no processes: starting one fails as it does on a desktop where the program is missing, and the lists are empty. The
/// only process there is is the page itself.
/// </summary>
public class Process : Component
{
	static readonly DateTime started = DateTime.Now;
	readonly bool isPage;

	public Process() { }
	Process(bool isPage) => this.isPage = isPage;

	public static Process GetCurrentProcess() => new(isPage: true);
	public static Process GetProcessById(int processId) => throw new ArgumentException($"Process with an Id of {processId} is not running.");
	public static Process GetProcessById(int processId, string machineName) => GetProcessById(processId);
	public static Process[] GetProcesses() => [];
	public static Process[] GetProcesses(string machineName) => [];
	public static Process[] GetProcessesByName(string? processName) => [];
	public static Process[] GetProcessesByName(string? processName, string machineName) => [];
	public static void EnterDebugMode() { }
	public static void LeaveDebugMode() { }

	public static Process? Start(ProcessStartInfo startInfo) => throw CannotStart(startInfo);
	public static Process Start(string fileName) => throw CannotStart(new ProcessStartInfo(fileName));
	public static Process Start(string fileName, string? arguments) => throw CannotStart(new ProcessStartInfo(fileName));
	public static Process Start(string fileName, Collections.Generic.IEnumerable<string> arguments) => throw CannotStart(new ProcessStartInfo(fileName));
	public bool Start() => throw CannotStart(StartInfo);

	/// <summary>2: the program was not found, which every caller has to expect.</summary>
	static Win32Exception CannotStart(ProcessStartInfo start) => new(2, $"A web page cannot start '{start.FileName}'.");

	public ProcessStartInfo StartInfo { get; set; } = new();
	public bool EnableRaisingEvents { get; set; }
	public ISynchronizeInvoke? SynchronizingObject { get; set; }
	public event EventHandler? Exited;
	public event DataReceivedEventHandler? OutputDataReceived;
	public event DataReceivedEventHandler? ErrorDataReceived;

	void RequirePage()
	{
		if (!isPage)
			throw new InvalidOperationException("No process is associated with this object.");
	}

	T OfPage<T>(T value)
	{
		RequirePage();
		return value;
	}

	static PlatformNotSupportedException NotSupported() => new("A web page has no processes.");

	public int Id => OfPage(Environment.ProcessId);
	public string ProcessName => OfPage("OpenDevelop");
	public string MachineName => ".";
	public int SessionId => OfPage(0);
	public DateTime StartTime => OfPage(started);
	public bool HasExited => OfPage(false);
	public bool Responding => OfPage(true);
	public int ExitCode => throw new InvalidOperationException("The page is running.");
	public DateTime ExitTime => throw new InvalidOperationException("The page is running.");
	public string MainWindowTitle => OfPage("");
	public IntPtr MainWindowHandle => OfPage(IntPtr.Zero);
	public ProcessModule? MainModule => OfPage(new ProcessModule());
	public ProcessModuleCollection Modules => new([]);
	public ProcessThreadCollection Threads => new([]);
	public int BasePriority => OfPage(8);
	public ProcessPriorityClass PriorityClass { get; set; } = ProcessPriorityClass.Normal;
	public int HandleCount => OfPage(0);
	public IntPtr Handle => throw NotSupported();
	public SafeProcessHandle SafeHandle => throw NotSupported();

	public TimeSpan TotalProcessorTime => OfPage(DateTime.Now - started);
	public TimeSpan UserProcessorTime => TotalProcessorTime;
	public TimeSpan PrivilegedProcessorTime => OfPage(TimeSpan.Zero);
	public long WorkingSet64 => OfPage(GC.GetTotalMemory(false));
	public long PeakWorkingSet64 => WorkingSet64;
	public long PrivateMemorySize64 => WorkingSet64;
	public long VirtualMemorySize64 => WorkingSet64;
	public long PeakVirtualMemorySize64 => WorkingSet64;
	public long PagedMemorySize64 => OfPage(0L);
	public long PeakPagedMemorySize64 => OfPage(0L);

	public StreamReader StandardOutput => throw new InvalidOperationException("StandardOut has not been redirected or the process hasn't started yet.");
	public StreamReader StandardError => throw new InvalidOperationException("StandardError has not been redirected or the process hasn't started yet.");
	public StreamWriter StandardInput => throw new InvalidOperationException("StandardIn has not been redirected or the process hasn't started yet.");
	public void BeginOutputReadLine() => throw new InvalidOperationException("The process hasn't started yet.");
	public void BeginErrorReadLine() => throw new InvalidOperationException("The process hasn't started yet.");
	public void CancelOutputRead() { }
	public void CancelErrorRead() { }

	/// <summary>The page does not end while someone waits in it.</summary>
	public void WaitForExit() => throw NotSupported();
	public bool WaitForExit(int milliseconds) => OfPage(false);
	public bool WaitForExit(TimeSpan timeout) => OfPage(false);
	public Task WaitForExitAsync(CancellationToken cancellationToken = default) => Task.Delay(Timeout.Infinite, cancellationToken);
	public bool WaitForInputIdle() => OfPage(true);
	public bool WaitForInputIdle(int milliseconds) => OfPage(true);
	public bool CloseMainWindow() => OfPage(false);
	public void Kill() => Kill(false);
	public void Kill(bool entireProcessTree) => throw new InvalidOperationException("No process is associated with this object.");
	public void Close() { }
	public void Refresh() { }

	protected void OnExited() => Exited?.Invoke(this, EventArgs.Empty);
	public override string ToString() => isPage ? $"{typeof(Process)} ({ProcessName})" : typeof(Process).ToString();
}

public delegate void DataReceivedEventHandler(object sender, DataReceivedEventArgs e);

public class DataReceivedEventArgs : EventArgs
{
	internal DataReceivedEventArgs(string? data) => Data = data;
	public string? Data { get; }
}

/// <summary>The page, as a program file.</summary>
public class ProcessModule : Component
{
	internal ProcessModule() { }
	public string ModuleName => IO.Path.GetFileName(FileName);
	public string FileName => IO.Path.Combine(AppContext.BaseDirectory, "OpenDevelop");
	public IntPtr BaseAddress => IntPtr.Zero;
	public IntPtr EntryPointAddress => IntPtr.Zero;
	public int ModuleMemorySize => 0;
	public FileVersionInfo FileVersionInfo => FileVersionInfo.GetVersionInfo(FileName);
}

public class ProcessModuleCollection : ReadOnlyCollectionBase
{
	protected ProcessModuleCollection() { }
	public ProcessModuleCollection(ProcessModule[] processModules) => InnerList.AddRange(processModules);
	public ProcessModule this[int index] => (ProcessModule)InnerList[index]!;
	public int IndexOf(ProcessModule module) => InnerList.IndexOf(module);
	public bool Contains(ProcessModule module) => InnerList.Contains(module);
	public void CopyTo(ProcessModule[] array, int index) => InnerList.CopyTo(array, index);
}

public class ProcessThread : Component
{
	internal ProcessThread() { }
	public int Id => 0;
}

public class ProcessThreadCollection : ReadOnlyCollectionBase
{
	protected ProcessThreadCollection() { }
	public ProcessThreadCollection(ProcessThread[] processThreads) => InnerList.AddRange(processThreads);
	public ProcessThread this[int index] => (ProcessThread)InnerList[index]!;
	public int Add(ProcessThread thread) => InnerList.Add(thread);
	public bool Contains(ProcessThread thread) => InnerList.Contains(thread);
	public int IndexOf(ProcessThread thread) => InnerList.IndexOf(thread);
	public void CopyTo(ProcessThread[] array, int index) => InnerList.CopyTo(array, index);
}

public enum ProcessPriorityClass
{
	Normal = 32,
	Idle = 64,
	High = 128,
	RealTime = 256,
	BelowNormal = 16384,
	AboveNormal = 32768,
}

public enum ThreadPriorityLevel
{
	Idle = -15,
	Lowest = -2,
	BelowNormal = -1,
	Normal = 0,
	AboveNormal = 1,
	Highest = 2,
	TimeCritical = 15,
}

public enum ThreadState
{
	Initialized,
	Ready,
	Running,
	Standby,
	Terminated,
	Wait,
	Transition,
	Unknown,
}

public enum ThreadWaitReason
{
	Executive,
	FreePage,
	PageIn,
	SystemAllocation,
	ExecutionDelay,
	Suspended,
	UserRequest,
	EventPairHigh,
	EventPairLow,
	LpcReceive,
	LpcReply,
	VirtualMemory,
	PageOut,
	Unknown,
}

[AttributeUsage(AttributeTargets.All)]
public class MonitoringDescriptionAttribute(string description) : DescriptionAttribute(description)
{
}
