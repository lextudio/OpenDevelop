#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// The operating system's recycle bin (the Trash on macOS and Linux), and whether the files that the user deletes go there. The user
/// is asked at the first deletion; Tools > Options > Load/Save changes the answer.
/// </summary>
static class RecycleBin
{
	const string ChoiceProperty = "SharpDevelop.DeletedFilesGoToRecycleBin";

	/// <summary>A web page, a tablet and a phone have none that a program can reach.</summary>
	public static bool IsAvailable => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

	/// <summary>The user's answer, or null as long as there is none.</summary>
	public static bool? Choice {
		get => IsAvailable && SD.PropertyService.Contains(ChoiceProperty) ? SD.PropertyService.Get(ChoiceProperty, false) : null;
		set {
			if (value is { } choice)
				SD.PropertyService.Set(ChoiceProperty, choice);
			else
				SD.PropertyService.Remove(ChoiceProperty);
		}
	}

	/// <summary>Deletes a file or a folder in the way that the user chose, and for good as long as the user was not asked.</summary>
	/// <exception cref="IOException">It is still there: nothing is deleted for good because the recycle bin did not take it.</exception>
	/// <exception cref="OperationCanceledException">Windows asked whether to delete it for good, as its drive has no recycle bin, and the user said no.</exception>
	public static void Delete(string path, bool isDirectory)
	{
		if (Choice == true)
			Move(path);
		else if (isDirectory)
			Directory.Delete(path, recursive: true);
		else
			File.Delete(path);
	}

	/// <returns>Where it is now, if the system says so.</returns>
	internal static string? Move(string path)
	{
		// The systems' functions want a full path, and a folder without a slash at its end.
		path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		if (OperatingSystem.IsWindows())
			return MoveOnWindows(path);
		if (OperatingSystem.IsMacOS())
			return MoveOnMac(path);
		if (OperatingSystem.IsLinux())
			return MoveOnLinux(path);
		throw new PlatformNotSupportedException();
	}

	static IOException Failed(string path, string reason) => new($"'{path}' could not be moved to the recycle bin. {reason}");

	#region Windows
	static string? MoveOnWindows(string path)
	{
		// The function takes a list of paths, which an empty one ends.
		IntPtr paths = Marshal.StringToHGlobalUni(path + "\0");
		try {
			var operation = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = paths, fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING };
			int error = SHFileOperation(ref operation);
			if (operation.fAnyOperationsAborted)
				throw new OperationCanceledException();
			if (error != 0)
				throw Failed(path, ReasonOnWindows(error));
			return null;
		} finally {
			Marshal.FreeHGlobal(paths);
		}
	}

	/// <summary>Most codes are those of the system, such as 0x20 for a file in use. The function has some of its own, for which there is no text.</summary>
	internal static string ReasonOnWindows(int error)
		=> error is >= 0x71 and <= 0x88 or 0xB7 or > 0xFFFF ? $"(Error 0x{error:X})" : new System.ComponentModel.Win32Exception(error).Message;

	const uint FO_DELETE = 3;
	const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

	[StructLayout(LayoutKind.Sequential)]
	struct SHFILEOPSTRUCT
	{
		public IntPtr hwnd;
		public uint wFunc;
		public IntPtr pFrom;
		public IntPtr pTo;
		public ushort fFlags;
		[MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
		public IntPtr hNameMappings;
		public IntPtr lpszProgressTitle;
	}

	[DllImport("shell32.dll", EntryPoint = "SHFileOperationW", ExactSpelling = true)]
	static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);
	#endregion

	#region macOS
	/// <summary>-[NSFileManager trashItemAtURL:resultingItemURL:error:]</summary>
	static string? MoveOnMac(string path)
	{
		NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
		IntPtr pool = objc_autoreleasePoolPush();
		try {
			IntPtr url = Send(objc_getClass("NSURL"), "fileURLWithPath:", Send(objc_getClass("NSString"), "stringWithUTF8String:", path));
			IntPtr manager = Send(objc_getClass("NSFileManager"), "defaultManager");
			if (!objc_msgSend_trash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, out IntPtr result, out IntPtr error))
				throw Failed(path, Text(Send(error, "localizedDescription")) ?? "");
			return Text(Send(result, "path"));
		} finally {
			objc_autoreleasePoolPop(pool);
		}
	}

	static IntPtr Send(IntPtr receiver, string selector) => objc_msgSend(receiver, sel_registerName(selector));
	static IntPtr Send(IntPtr receiver, string selector, IntPtr argument) => objc_msgSend_object(receiver, sel_registerName(selector), argument);
	static IntPtr Send(IntPtr receiver, string selector, string argument) => objc_msgSend_text(receiver, sel_registerName(selector), argument);
	static string? Text(IntPtr text) => Marshal.PtrToStringUTF8(Send(text, "UTF8String"));

	const string ObjectiveC = "/usr/lib/libobjc.dylib";

	[DllImport(ObjectiveC)]
	static extern IntPtr objc_autoreleasePoolPush();
	[DllImport(ObjectiveC)]
	static extern void objc_autoreleasePoolPop(IntPtr pool);
	[DllImport(ObjectiveC)]
	static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
	[DllImport(ObjectiveC)]
	static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
	[DllImport(ObjectiveC)]
	static extern IntPtr objc_msgSend(IntPtr receiver, IntPtr selector);
	[DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	static extern IntPtr objc_msgSend_object(IntPtr receiver, IntPtr selector, IntPtr argument);
	[DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	static extern IntPtr objc_msgSend_text(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);
	[DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	[return: MarshalAs(UnmanagedType.I1)]
	static extern bool objc_msgSend_trash(IntPtr receiver, IntPtr selector, IntPtr url, out IntPtr result, out IntPtr error);
	#endregion

	/// <summary>GLib's command, which every desktop with a Trash has, knows the rules for other drives.</summary>
	static string? MoveOnLinux(string path)
	{
		var start = new ProcessStartInfo("gio") { ArgumentList = { "trash", "--", path }, RedirectStandardError = true };
		try {
			using Process gio = Process.Start(start)!;
			string error = gio.StandardError.ReadToEnd();
			gio.WaitForExit();
			return gio.ExitCode == 0 ? null : throw Failed(path, error.Trim());
		} catch (System.ComponentModel.Win32Exception e) {
			throw Failed(path, e.Message);
		}
	}
}
