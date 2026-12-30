using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ICSharpCode.SharpDevelop.Startup
{
	/// <summary>
	/// Registers the OpenAvalon Windows Forms host before any window code runs, when Windows Forms is there: OpenDevelop always
	/// ships it, a Keystone Shell product does not. It replaces the SDK's own registration (OpenAvalon.WinForms.Bootstrap.cs, off
	/// through OpenAvalonWinFormsBootstrap), which cannot do without the files. As there, it must come before the SDK's WPF
	/// registration: module initializers run in the order of the compiled files, and the SDK adds its file last.
	/// </summary>
	static class WindowsFormsStartup
	{
		// The rule is about libraries; the SDK does the same in every executable.
#pragma warning disable CA2255
		[ModuleInitializer]
#pragma warning restore CA2255
		internal static void Initialize()
		{
			// A test or design host that loads this assembly owns its own startup.
			if (Assembly.GetEntryAssembly() is { } entry && entry != typeof(WindowsFormsStartup).Assembly)
				return;
			WindowsDpiAwareness.Enable(); // must come before the registration below, which already runs code of WPF
			if (File.Exists(Path.Combine(AppContext.BaseDirectory, "OpenAvalon.WinForms.dll"))) {
				Register();
				EnableInterop();
			}
		}

		// Separate methods, so that the types are looked up only when they are there.
		[MethodImpl(MethodImplOptions.NoInlining)]
		static void Register()
		{
			var options = LibreWinForms.ProGPU.ProGpuStartupOptions.ParseArguments(Environment.GetCommandLineArgs().AsSpan(1));
			if (options.EnableNativeModalSessions)
				LibreWinForms.ProGPU.ProGpuPlatform.Register(enableNativeModalSessions: true);
			else
				LibreWinForms.ProGPU.ProGpuPlatform.Register();
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		static void EnableInterop() => System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
	}
}
