using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Windows;
using LibreWinForms.Platform;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Runs one `dotnet Program.dll` of the IDE or its terminal in the program process, which ends with it.</summary>
public static class ProgramHost
{
	static readonly TaskCompletionSource<int> applicationEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);
	static readonly string[] formsLibraries = ["System.Windows.Forms", "System.Drawing", "System.Private.Windows", "LibreWinForms.", "OpenAvalon.", "Microsoft.VisualBasic", "WindowsFormsIntegration"];
	static WorkerProtocol? running;
	static string ide = "", dotnet = "";
	static Action leaveScreen = () => { };

	/// <summary>Android's log, also when the program has the console.</summary>
	static readonly TextWriter log = Console.Out;

	static void Log(string text) => log.WriteLine("[program] " + text);

	internal static string SocketPath(string files) => Path.Combine(WorkerProtocol.SocketFolder(files), "program");

	/// <param name="stayAwake">Lets a program without a screen go on while the user is in another application; gets its name.</param>
	/// <param name="openScreen">Shows the screen of a WPF program, which then calls <see cref="CreateApplication"/>, and is told whether it is debugged.</param>
	/// <param name="leaveScreen">What <see cref="LeaveScreen"/> does.</param>
	/// <param name="closeScreen">Takes it away.</param>
	public static void Run(string files, Action<string> stayAwake, Action<bool> openScreen, Action leaveScreen, Action closeScreen)
	{
		ProgramHost.leaveScreen = leaveScreen;
		(ide, dotnet) = (Path.Combine(files, "ide"), Path.Combine(files, "dotnet"));
		using var listener = WorkerProtocol.Listen(SocketPath(files));
		var client = listener.Accept();
		int processId = ProgramConsole.ProcessOf(client);
		using var program = running = new WorkerProtocol(client);
		new Thread(() => RefuseOthers(listener)) { IsBackground = true }.Start();
		program.Gone.Register(() => {
			Log("stopped");
			closeScreen();
			Process.GetCurrentProcess().Kill();
		});
		AppDomain.CurrentDomain.UnhandledException += (_, e) => {
			// At once, before Android reports that the application has a defect.
			BuiltProgram.Report(e.ExceptionObject, program.Error);
			if (DebugChannel.IsInUse)
				return; // The runtime tells the debugger next, and then ends the process. `dotnet` gives the same exit code for that.
			program.SendExitCode(BuiltProgram.Aborted);
			closeScreen();
			Process.GetCurrentProcess().Kill();
		};
		AppDomain.CurrentDomain.ProcessExit += (_, _) => program.SendExitCode(Environment.ExitCode); // Environment.Exit
		int code = Start(program, processId, Path.Combine(files, "program", "System.Console.dll"), stayAwake, openScreen);
		Log($"{string.Join(' ', program.Arguments)}: exit {code}");
		program.SendExitCode(code);
		closeScreen();
		DebugChannel.WaitForDetach();
	}

	/// <summary>For the debugger, which evaluates it when the program has stopped: lets Android put the IDE in front of the program's screen.</summary>
	public static void LeaveScreen() => leaveScreen();

	static void RefuseOthers(Socket listener)
	{
		try {
			while (true) {
				using var other = new WorkerProtocol(listener.Accept());
				other.Error.WriteLine("Another program is running. Android runs one at a time.");
				other.SendExitCode(1);
			}
		} catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException) {
			// The program has ended.
		}
	}

	static int Start(WorkerProtocol program, int processId, string consoleFile, Action<string> stayAwake, Action<bool> openScreen)
	{
		string file = Path.GetFullPath(program.Arguments[0], program.Folder);
		if (!File.Exists(file)) {
			program.Error.WriteLine(file + " does not exist.");
			return 1;
		}
		foreach (var (name, value) in program.Environment)
			Environment.SetEnvironmentVariable(name, value);
		Directory.SetCurrentDirectory(program.Folder);
		string folder = Path.GetDirectoryName(file)!;
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", folder + "/");
		DebugChannel.WaitForDebugger(program.Environment);
		if (BuiltProgram.HasWindows(file)) {
			openScreen(DebugChannel.IsInUse);
			return applicationEnd.Task.Result;
		}
		stayAwake(Path.GetFileNameWithoutExtension(file));
		string aspNetCore = Path.Combine(dotnet, "shared/Microsoft.AspNetCore.App");
		var context = new BuiltProgram.ConsoleContext([folder, .. Directory.Exists(aspNetCore) ? Directory.GetDirectories(aspNetCore) : []], consoleFile);
		new ProgramConsole(program, processId).Connect(context.LoadFromAssemblyPath(consoleFile));
		Assembly assembly = context.LoadFromAssemblyPath(file);
		BuiltProgram.SetEntry(assembly, file, program.Arguments[1..]);
		return BuiltProgram.Call(assembly, program.Arguments[1..]);
	}

	/// <summary>The application of the program with windows, on the thread of its screen.</summary>
	/// <param name="startForms">Gives Windows Forms the screen.</param>
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static Application CreateApplication(Action startForms)
	{
		var program = running!;
		string file = Path.GetFullPath(program.Arguments[0], program.Folder), folder = Path.GetDirectoryName(file)!;
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			// Windows Forms is not in the package. The IDE's fits the package's WPF, whatever version the program was built with.
			bool isForms = formsLibraries.Any(start => name.Name!.StartsWith(start, StringComparison.Ordinal));
			string? library = (isForms ? new[] { ide, folder } : [folder]).Select(place => Path.Combine(place, name.CultureName ?? "", name.Name + ".dll")).FirstOrDefault(File.Exists);
			return library == null ? null : context.LoadFromAssemblyPath(library);
		};
		Console.SetOut(program.Output);
		Console.SetError(program.Error);
		try {
			Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
			// Its module initializer starts OpenAvalon for a desktop, unless something else is the program: here the package has started it.
			Assembly.SetEntryAssembly(typeof(ProgramHost).Assembly);
			RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
			BuiltProgram.SetEntry(assembly, file, program.Arguments[1..]);
			if (BuiltProgram.IsForms(assembly))
				return CreateForms(startForms, () => BuiltProgram.CallHere(assembly, program.Arguments[1..]));
			var application = (Application)BuiltProgram.CreateApplication(assembly);
			application.Exit += (_, e) => applicationEnd.TrySetResult(e.ApplicationExitCode);
			return application;
		} catch (Exception ex) {
			BuiltProgram.Report(ex, program.Error);
			applicationEnd.TrySetResult(BuiltProgram.Aborted);
			return Application.Current ?? new Application(); // It shows nothing until the process ends.
		}
	}

	/// <summary>Android's loop runs an application of WPF. It calls Main, whose own loop handles Android's messages then, like that of a dialog.</summary>
	static Application CreateForms(Action start, Func<int> main)
	{
		var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
		application.Startup += (_, _) => application.Dispatcher.BeginInvoke(() => {
			// A program of Windows Forms has none, and may create its own.
			foreach (var (field, value) in new (string, object?)[] { ("_appInstance", null), ("_appCreatedInThisAppDomain", false) })
				(typeof(Application).GetField(field, BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingFieldException(nameof(Application), field)).SetValue(null, value);
			start();
			applicationEnd.TrySetResult(main());
		});
		return application;
	}

	/// <summary>Does what the button in the title bar of the form or message in front does. One without that button stays.</summary>
	public static void CloseForm()
	{
		object desktop = LibrePlatform.Current.Windows; // The web version's Desktop
		if (desktop.GetType().GetProperty("ActiveWindow")!.GetValue(desktop) is ILibreWindow { CanClose: true } window)
			window.GetType().GetMethod("Close")!.Invoke(window, BindingFlags.DoNotWrapExceptions, null, null, null);
	}
}
