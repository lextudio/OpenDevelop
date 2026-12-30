// Copyright (c) 2026 LeXtudio Inc.
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.Runtime.InteropServices;

namespace ICSharpCode.SharpDevelop.Startup
{
	/// <summary>
	/// Makes the IDE per-monitor DPI aware on Windows. Without it WPF makes the process only system DPI aware, and Windows
	/// then stretches the finished windows as pictures on a screen with another scale, which blurs all text.
	/// </summary>
	/// <remarks>
	/// It is a call and not an entry of an application manifest, because the IDE runs in <c>dotnet.exe</c>, whose manifest is
	/// not ours; the launchers start that as well. The first call in a process wins, and the module initializer of WPF makes
	/// one, so this has to come before any code of WPF or Windows Forms: <see cref="WindowsFormsStartup"/> calls it, which runs
	/// before <c>Main</c>.
	/// </remarks>
	static class WindowsDpiAwareness
	{
		static readonly IntPtr PerMonitorV2 = new(-4);

		/// <summary>Returns whether the process is per-monitor aware (version 2) from now on because of this call.</summary>
		public static bool Enable()
		{
			if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) // the first version that knows version 2
				return false;
			try {
				return SetProcessDpiAwarenessContext(PerMonitorV2);
			} catch (EntryPointNotFoundException) {
				return false;
			}
		}

		[DllImport("user32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool SetProcessDpiAwarenessContext(IntPtr value);
	}
}
