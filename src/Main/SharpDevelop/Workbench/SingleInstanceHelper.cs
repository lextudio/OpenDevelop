// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// A start with files while OpenDevelop is already open: the user chooses the window that opens them, a new one or one of those
	/// that are open.
	/// </summary>
	static class SingleInstanceHelper
	{
		/// <summary>Set by the start of the desktop program; the hosts of other platforms and the tests have one window each.</summary>
		internal static bool IsEnabled { get; set; }

		static long lastActive;
		static string title = "";

		static RunningWindows CreateRunningWindows()
			=> new RunningWindows(Path.Combine(SD.PropertyService.ConfigDirectory, "windows"), AppContext.BaseDirectory);

		/// <summary>Asks for the window. True when this process has nothing left to do: another one has the files, or the user cancelled.</summary>
		public static bool OpenFilesInPreviousInstance(string[] fileList)
		{
			if (!IsEnabled)
				return false;
			var running = CreateRunningWindows();
			var windows = Task.Run(() => running.FindAsync(Environment.ProcessId)).GetAwaiter().GetResult();
			if (windows.Count == 0)
				return false;

			var files = fileList.Select(Path.GetFullPath).ToArray();
			// Without the splash no window came before this one.
			ICSharpCode.SharpDevelop.Startup.PortableTextCompatibility.Initialize();
			var dialog = new ChooseWindowDialog(files, windows);
			if (Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window != dialog && window.IsVisible) is { } splash) {
				dialog.Owner = splash;
				dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
			}
			if (dialog.ShowDialog() != true)
				return true;
			if (dialog.SelectedWindow is not { } chosen)
				return false;
			// Windows lets only the program the user works with bring a window to the front, and that is this one.
			if (OperatingSystem.IsWindows())
				AllowSetForegroundWindow(chosen.ProcessId);
			// A window that was closed in the meantime: the files open here.
			return Task.Run(() => running.OpenAsync(chosen.ProcessId, files)).GetAwaiter().GetResult();
		}

		/// <summary>From now on the main window takes files of later starts.</summary>
		internal static void Listen(Window mainWindow, Func<string[], Task> open)
		{
			if (!IsEnabled)
				return;
			title = mainWindow.Title;
			lastActive = DateTime.UtcNow.Ticks;
			System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Window.TitleProperty, typeof(Window))
				.AddValueChanged(mainWindow, (_, _) => Volatile.Write(ref title, mainWindow.Title));
			mainWindow.Activated += (_, _) => Interlocked.Exchange(ref lastActive, DateTime.UtcNow.Ticks);

			var closed = new CancellationTokenSource();
			mainWindow.Closed += (_, _) => closed.Cancel();
			var running = CreateRunningWindows();
			_ = Task.Run(async () => {
				try {
					await running.ServeAsync(Environment.ProcessId, () => (Volatile.Read(ref title), Interlocked.Read(ref lastActive)),
						files => SD.MainThread.InvokeAsyncAndForget(() => Take(mainWindow, files, open)), closed.Token);
				} catch (Exception ex) {
					LoggingService.Warn("This window cannot take files of a later start", ex);
				}
			});
		}

		static void Take(Window mainWindow, string[] files, Func<string[], Task> open)
		{
			if (mainWindow.WindowState == System.Windows.WindowState.Minimized) {
				// RestoreWindow only posts a message to Windows, and the window would be activated before it is restored.
				if (OperatingSystem.IsWindows())
					ShowWindow(new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle, Restore);
				else
					SystemCommands.RestoreWindow(mainWindow);
			}
			mainWindow.Activate();
			open(files).FireAndForget();
		}

		[DllImport("user32.dll")]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool AllowSetForegroundWindow(int processId);

		const int Restore = 9; // SW_RESTORE: a window that was maximized is maximized again

		[DllImport("user32.dll")]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool ShowWindow(IntPtr window, int command);
	}
}
