using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.PackagedApp
{
	/// <summary>
	/// Starts an installed packaged app suspended, so a debugger can be attached before its first instruction runs.
	/// <c>IPackageDebugSettings.EnableDebugging</c> makes Windows create the app's process with its only thread suspended and run
	/// the given command line with <c>-p &lt;pid&gt; -tid &lt;tid&gt;</c> appended; the process stays suspended after that command
	/// has exited until the debugger resumes the thread (checked on Rebound.Shell: one thread, Wait/Suspended). The command line is
	/// a generated batch file that writes its arguments to a file, which this class reads.
	/// </summary>
	public static class PackagedAppActivation
	{
		/// <summary>The process and thread Windows named on the debugger command line, or null.</summary>
		public static (int ProcessId, int ThreadId)? ParseDebuggerArguments(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				return null;
			var match = Regex.Match(text, @"-p\s+(\d+)\s+-tid\s+(\d+)", RegexOptions.IgnoreCase);
			return match.Success ? (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : null;
		}

		/// <summary>The batch file's text: it writes its arguments (what Windows appends) to <paramref name="outputFile"/>.</summary>
		public static string BuildHelperScript(string outputFile)
		{
			return "@echo off\r\necho %* > \"" + outputFile + ".tmp\"\r\nmove /y \"" + outputFile + ".tmp\" \"" + outputFile + "\" > nul\r\n";
		}

		/// <summary>The family name of an app user model id ("Family!App").</summary>
		public static string GetPackageFamilyName(string appUserModelId)
		{
			int bang = appUserModelId?.IndexOf('!') ?? -1;
			return bang > 0 ? appUserModelId.Substring(0, bang) : null;
		}

		/// <summary>
		/// Activates <paramref name="appUserModelId"/> suspended under a debugger command line and returns its process and main
		/// thread. <paramref name="disableDebugging"/> must be called once the debugger has the process (or when giving up), because
		/// the setting persists until cleared.
		/// </summary>
		public static async Task<SuspendedPackagedApp> ActivateSuspendedAsync(string appUserModelId, TimeSpan timeout)
		{
			if (!OperatingSystem.IsWindows())
				throw new PlatformNotSupportedException("Packaged apps run on Windows only.");
			string family = GetPackageFamilyName(appUserModelId) ?? throw new ArgumentException("Not an app user model id: " + appUserModelId);
			string fullName = Native.FindPackageFullName(family) ?? throw new InvalidOperationException("The package " + family + " is not registered.");

			string directory = Path.Combine(Path.GetTempPath(), "od-packaged-debug-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			string output = Path.Combine(directory, "arguments.txt");
			string script = Path.Combine(directory, "attach.cmd");
			File.WriteAllText(script, BuildHelperScript(output), Encoding.ASCII);

			var settings = (Native.IPackageDebugSettings)new Native.PackageDebugSettingsClass();
			Marshal.ThrowExceptionForHR(settings.EnableDebugging(fullName, "cmd.exe /c \"" + script + "\"", IntPtr.Zero));
			bool cleared = false;
			Action disable = () => {
				if (cleared) return;
				cleared = true;
				try { settings.DisableDebugging(fullName); } catch (COMException) { }
				try { Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
			};
			try {
				var manager = (Native.IApplicationActivationManager)new Native.ApplicationActivationManagerClass();
				Marshal.ThrowExceptionForHR(manager.ActivateApplication(appUserModelId, null, 0, out uint activatedPid));

				var deadline = DateTime.UtcNow + timeout;
				while (DateTime.UtcNow < deadline) {
					if (File.Exists(output)) {
						var parsed = ParseDebuggerArguments(File.ReadAllText(output));
						if (parsed != null)
							return new SuspendedPackagedApp(parsed.Value.ProcessId, parsed.Value.ThreadId, disable);
					}
					await Task.Delay(50).ConfigureAwait(false);
				}
				throw new TimeoutException("Windows did not report the suspended process of " + appUserModelId + " (activated as process " + activatedPid + ").");
			} catch {
				disable();
				throw;
			}
		}

		sealed class Native
		{
			[ComImport, Guid("F27C3930-8029-4AD1-94E3-3DBA417810C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
			internal interface IPackageDebugSettings
			{
				[PreserveSig] int EnableDebugging([MarshalAs(UnmanagedType.LPWStr)] string packageFullName, [MarshalAs(UnmanagedType.LPWStr)] string debuggerCommandLine, IntPtr environment);
				[PreserveSig] int DisableDebugging([MarshalAs(UnmanagedType.LPWStr)] string packageFullName);
			}

			[ComImport, Guid("B1AEC16F-2383-4852-B0E9-8F0B1DC66B4D")]
			internal class PackageDebugSettingsClass { }

			[ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
			internal interface IApplicationActivationManager
			{
				[PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
			}

			[ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
			internal class ApplicationActivationManagerClass { }

			[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
			static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count, IntPtr packageFullNames, ref uint bufferLength, IntPtr buffer);

			internal static string FindPackageFullName(string familyName)
			{
				uint count = 0, length = 0;
				GetPackagesByPackageFamily(familyName, ref count, IntPtr.Zero, ref length, IntPtr.Zero);
				if (count == 0)
					return null;
				IntPtr names = Marshal.AllocHGlobal((int)count * IntPtr.Size);
				IntPtr buffer = Marshal.AllocHGlobal((int)length * 2);
				try {
					if (GetPackagesByPackageFamily(familyName, ref count, names, ref length, buffer) != 0 || count == 0)
						return null;
					return Marshal.PtrToStringUni(Marshal.ReadIntPtr(names));
				} finally {
					Marshal.FreeHGlobal(names);
					Marshal.FreeHGlobal(buffer);
				}
			}

			[DllImport("kernel32.dll", SetLastError = true)]
			static extern IntPtr OpenThread(uint desiredAccess, bool inheritHandle, uint threadId);

			[DllImport("kernel32.dll", SetLastError = true)]
			static extern int ResumeThread(IntPtr thread);

			[DllImport("kernel32.dll")]
			static extern bool CloseHandle(IntPtr handle);

			internal static void ResumeThread(int threadId)
			{
				IntPtr thread = OpenThread(0x0002 /* THREAD_SUSPEND_RESUME */, false, (uint)threadId);
				if (thread == IntPtr.Zero)
					throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
				try {
					int previous;
					do {
						previous = ResumeThread(thread);
					} while (previous > 1);
					if (previous < 0)
						throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
				} finally {
					CloseHandle(thread);
				}
			}
		}

		/// <summary>A packaged app's process that Windows created suspended for a debugger.</summary>
		public sealed class SuspendedPackagedApp
		{
			readonly Action disable;

			internal SuspendedPackagedApp(int processId, int threadId, Action disable)
			{
				ProcessId = processId;
				ThreadId = threadId;
				this.disable = disable;
			}

			public int ProcessId { get; }
			public int ThreadId { get; }

			/// <summary>Lets the app run, then clears the debug setting so a normal start of the package is not affected.</summary>
			public void Resume()
			{
				try {
					Native.ResumeThread(ThreadId);
				} finally {
					disable();
				}
			}

			/// <summary>Clears the debug setting without resuming (the app is left suspended; the caller ends the process).</summary>
			public void Abandon() => disable();
		}
	}
}
