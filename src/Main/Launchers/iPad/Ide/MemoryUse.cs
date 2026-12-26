using System.Runtime.InteropServices;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// iPadOS ends an application that takes more memory than it allows, without a message. The log has the use whenever it has changed much, so
/// that such an end can be told from a crash, and the status bar warns before it.
/// </summary>
static unsafe class MemoryUse
{
	const int Megabyte = 1 << 20, Step = 100;
	/// <summary>In MB: large solutions have taken 2100, and one build can take 300.</summary>
	const int Enough = 2500, Short = 400;
	/// <summary>TASK_VM_INFO, and where its phys_footprint is: what iPadOS counts.</summary>
	const int VirtualMemory = 22, Footprint = 144;

	static Timer? timer;
	static volatile bool canWarn;

	/// <summary>In MB.</summary>
	public static int Used
	{
		get {
			int* info = stackalloc int[128];
			int length = 128;
			return task_info(task_self_trap(), VirtualMemory, info, &length) == 0 ? (int)(*(long*)((byte*)info + Footprint) / Megabyte) : 0;
		}
	}

	/// <summary>In MB: what the application may still take.</summary>
	public static int Left => (int)(os_proc_available_memory() / (nuint)Megabyte);

	public static void Watch()
	{
		int logged = 0;
		timer = new Timer(_ => {
			int used = Used, left = Left;
			if (canWarn && left is > 0 and < Short) {
				canWarn = false;
				Say($"OpenDevelop uses {used} MB of memory. iPadOS will end it when it takes {left} MB more, so save your files and start it again.");
			}
			if (Math.Abs(used - logged) < Step)
				return;
			logged = used;
			IdeStart.Log($"{used} MB of memory used, {left} MB left");
		}, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
	}

	/// <summary>Once the workbench is there.</summary>
	public static void Connect()
	{
		if (Left is > 0 and var left && Used + left is var all and < Enough)
			Say($"iPadOS allows OpenDevelop {all} MB of memory here. A large solution needs more.");
		canWarn = true;
	}

	static void Say(string text) => SD.MainThread.InvokeAsyncAndForget(() => SD.StatusBar.SetMessage(text, highlighted: true));

	[DllImport("libSystem.dylib")]
	static extern uint task_self_trap();

	[DllImport("libSystem.dylib")]
	static extern int task_info(uint task, int kind, int* info, int* length);

	[DllImport("libSystem.dylib")]
	static extern nuint os_proc_available_memory();
}
