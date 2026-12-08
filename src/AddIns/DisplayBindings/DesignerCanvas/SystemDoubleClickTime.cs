using System;
using System.Runtime.InteropServices;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// The operating system's double-click interval: the user's mouse setting (macOS
/// <c>NSEvent.doubleClickInterval</c>, Windows <c>GetDoubleClickTime</c>), 500 ms where neither is available.
/// LibreWPF does not populate <c>MouseButtonEventArgs.ClickCount</c>, so the surface pairs presses
/// itself and must use the interval the user chose rather than a fixed one.
/// </summary>
static class SystemDoubleClickTime
{
	static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(500);
	static TimeSpan? cached;

	/// <summary>The interval within which a second press completes a double-click. Read once:
	/// the setting is consulted at the first press.</summary>
	public static TimeSpan Interval => cached ??= Read();

	static TimeSpan Read()
	{
		try {
			if (OperatingSystem.IsMacOS()) {
				// +[NSEvent doubleClickInterval] returns an NSTimeInterval (seconds) in a float register;
				// macOS ships arm64 only, where plain objc_msgSend covers a double return.
				var seconds = objc_msgSend_double(objc_getClass("NSEvent"), sel_registerName("doubleClickInterval"));
				if (seconds > 0 && seconds < 60)
					return TimeSpan.FromSeconds(seconds);
			} else if (OperatingSystem.IsWindows()) {
				var milliseconds = GetDoubleClickTime();
				if (milliseconds > 0)
					return TimeSpan.FromMilliseconds(milliseconds);
			}
		} catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) {
		}
		return DefaultInterval;
	}

	[DllImport("/usr/lib/libobjc.dylib")]
	static extern IntPtr objc_getClass(string name);
	[DllImport("/usr/lib/libobjc.dylib")]
	static extern IntPtr sel_registerName(string name);
	[DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
	static extern double objc_msgSend_double(IntPtr receiver, IntPtr selector);
	[DllImport("user32.dll")]
	static extern uint GetDoubleClickTime();
}
