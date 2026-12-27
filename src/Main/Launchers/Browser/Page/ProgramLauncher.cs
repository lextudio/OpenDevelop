using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using System.Text;
using System.Windows;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;
using LibreWPF.Hosting;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What runs in place of the IDE in a tab of its own (wwwroot/program.js), which uses the page's runtime once more: a WPF or Windows Forms
/// program that the user has built. The page's OpenAvalon draws its windows, not the desktop's one beside the program.</summary>
static partial class ProgramLauncher
{
	const int Aborted = 134;
	const BindingFlags AllMembers = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	/// <summary>Whether this page is for a program.</summary>
	[JSImport("globalThis.shell.isProgram")]
	public static partial bool IsWanted();

	/// <summary>Writes the program's files, and gives its assembly and then its arguments.</summary>
	[JSImport("globalThis.shell.program.prepare")]
	private static partial string[] Prepare();

	/// <summary>NAME=value</summary>
	[JSImport("globalThis.shell.program.environment")]
	private static partial string[] EnvironmentOfProgram();

	[JSImport("globalThis.shell.program.folder")]
	private static partial string Folder();

	[JSImport("globalThis.shell.program.print")]
	private static partial void Print(bool isError, string text);

	/// <summary>Tells the IDE, and then closes the tab.</summary>
	[JSImport("globalThis.shell.program.end")]
	private static partial void End(int exitCode);

	/// <summary>Whether the IDE debugs the program; the files of the debugger are in <see cref="DebuggerFolder"/> then.</summary>
	[JSImport("globalThis.shell.program.isDebugged")]
	private static partial bool IsDebugged();

	[JSImport("globalThis.shell.program.nextRequest")]
	private static partial string? NextRequest();

	[JSImport("globalThis.shell.program.setWaiting")]
	private static partial void SetWaiting(bool isWaiting);

	/// <param name="taken">Requests have come while the program does not wait for them.</param>
	[JSImport("globalThis.shell.program.listen")]
	private static partial void Listen([JSMarshalAs<JSType.Function>] Action taken);

	/// <param name="kind">A RunMessage</param>
	[JSImport("globalThis.shell.program.send")]
	private static partial void Send(int kind, string text);

	/// <summary>OpenAvalon's own, for Window.ShowDialog. program.js decides how long a frame takes while the program is stopped.</summary>
	[DllImport("openavalon_wait", EntryPoint = "openavalon_wait_for_frame")]
	private static extern void WaitForFrame();

	[DllImport("openavalon_wait", EntryPoint = "openavalon_cannot_wait")]
	private static extern int CannotWait();

	/// <summary>FormsFolder has Windows Forms, which only a program with windows of it gets.</summary>
	const string DebuggerFolder = "/debugger/", FormsFolder = "/forms/", FormsPlatform = "OpenDevelop.Launchers.Browser.WindowsForms";

	static bool hasEnded;
	static Action<int>? ending;
	static Action<bool, string> print = Print;

	/// <summary>Runs the program to its end, and does not return.</summary>
	public static Application Run()
	{
		int exitCode;
		try {
			string[] commandLine = Prepare();
			if (IsDebugged())
				RunDebugger(); // Does not return.
			exitCode = RunMain(commandLine[0], commandLine[1..], Folder(), EnvironmentOfProgram(), AssemblyLoadContext.Default.LoadFromAssemblyPath);
		} catch (Exception e) {
			Report(e);
			exitCode = Aborted;
		}
		EndOnce(exitCode);
		throw new OperationCanceledException("The program has ended.");
	}

	static void RunDebugger()
	{
		AssemblyLoadContext.Default.LoadFromAssemblyPath(DebuggerFolder + "Mono.Cecil.dll");
		Assembly.LoadFrom(DebuggerFolder + "Mono.Cecil.Rocks.dll");
		Type debugger = AssemblyLoadContext.Default.LoadFromAssemblyPath(DebuggerFolder + "OpenDevelop.Launchers.Browser.TabDebugger.dll").GetType("TabDebugger", throwOnError: true)!;
		T Get<T>(string name) where T : Delegate => debugger.GetMethod(name)!.CreateDelegate<T>();
		Listen(Get<Action>("TakeRequests"));
		ending = Get<Action<int>>("End");
		print = Get<Action<bool, string>>("Print");
		Get<Action<Action<int, string>, Func<string?>, Action, Action<bool>, Func<string, string[], string, string[], Func<string, Assembly>, int>, Action<int>>>("Run")
			(Send, NextRequest, WaitForFrame, SetWaiting, RunDebugged, EndOnce);
	}

	static int RunDebugged(string program, string[] arguments, string folder, string[] environment, Func<string, Assembly> load)
	{
		try {
			return RunMain(program, arguments, folder, environment, load);
		} catch (Exception e) {
			Report(e);
			return Aborted;
		}
	}

	static int RunMain(string program, string[] arguments, string folder, string[] environment, Func<string, Assembly> load)
	{
		string file = Path.GetFullPath(program, folder), home = Path.GetDirectoryName(file)!;
		foreach (string variable in environment) {
			if (variable.IndexOf('=') is > 0 and var end)
				Environment.SetEnvironmentVariable(variable[..end], variable[(end + 1)..]);
		}
		Directory.CreateDirectory(folder);
		Directory.SetCurrentDirectory(folder);
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", home + "/");
		bool isForms = Directory.Exists(FormsFolder);
		// Now, as the runtime looks beside the program first, where its own copy for a desktop is.
		foreach (string library in isForms ? Directory.GetFiles(FormsFolder, "*.dll") : [])
			AssemblyLoadContext.Default.LoadFromAssemblyPath(library);
		AssemblyLoadContext.Default.Resolving += (_, name) => {
			string library = Path.Combine(home, name.CultureName ?? "", name.Name + ".dll");
			return File.Exists(library) ? load(library) : null;
		};
		Console.SetOut(new PageWriter(isError: false));
		Console.SetError(new PageWriter(isError: true));

		Assembly assembly = load(file);
		MethodInfo main = assembly.EntryPoint ?? throw new InvalidOperationException($"{file} has no entry point.");
		// Its module initializer starts OpenAvalon for a desktop, unless something else is the program: here the page has started it.
		Assembly.SetEntryAssembly(typeof(ProgramLauncher).Assembly);
		typeof(Environment).GetMethod("SetCommandLineArgs", AllMembers, [typeof(string[])])?.Invoke(null, [(string[])[file, .. arguments]]);
		if (isForms)
			RuntimeHelpers.RunModuleConstructor(Assembly.Load("System.Windows.Forms").ManifestModule.ModuleHandle);
		RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
		// F# has no module initializers: OpenAvalon.Sdk's code for F# (OpenAvalon.Wpf.Bootstrap.fs) would start with the first window. It does nothing twice.
		assembly.GetType("ProGpu.Wpf.Sdk.PortableBootstrap")?.GetMethod("ensure", AllMembers)?.Invoke(null, BindingFlags.DoNotWrapExceptions, null, null, null);
		if (isForms)
			StartForms();
		Assembly.SetEntryAssembly(assembly);
		AppDomain.CurrentDomain.ProcessExit += (_, _) => EndOnce(Environment.ExitCode); // Environment.Exit

		object? result = main.Invoke(null, BindingFlags.DoNotWrapExceptions, null, main.GetParameters().Length == 0 ? [] : [arguments], null);
		int exitCode = result as int? ?? Environment.ExitCode;
		// Where the page owns the event loop, Application.Run may only show the window and return.
		return Application.Current is { } application && !application.Dispatcher.HasShutdownStarted ? WaitForEnd(application) : exitCode;
	}

	/// <summary>Gives Windows Forms the page in place of a desktop.</summary>
	static void StartForms()
	{
		LibreWpfSurfaceHost host = LibreWpfWindowRouter.Hosts[0];
		Assembly.Load(FormsPlatform).GetType(FormsPlatform + ".FormsPlatform", throwOnError: true)!.GetMethod("Start")!
			.CreateDelegate<Action<ProGpuWpfCompositionTarget, Action, Action<Func<bool>>, Func<bool>, Func<double>>>()
			(host.Target, host.InvalidateRender, condition => LibreWpfSurfaceHost.NestedLoop?.Invoke(condition), () => CannotWait() == 0, () => host.PopupDeviceScale);
		EndAtUnhandledException();
	}

	static int WaitForEnd(Application application)
	{
		int exitCode = 0;
		var frame = new DispatcherFrame();
		application.Exit += (_, e) => {
			exitCode = e.ApplicationExitCode;
			frame.Continue = false;
		};
		EndAtUnhandledException();
		Dispatcher.PushFrame(frame);
		return exitCode;
	}

	/// <summary>The page's input calls the dispatcher without a frame below it, so nobody else would learn of an exception there. Later than the
	/// program's own handlers, which may handle it.</summary>
	static void EndAtUnhandledException()
		=> Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => {
			if (e.Handled)
				return;
			Report(e.Exception);
			EndOnce(Aborted);
		});

	static void EndOnce(int exitCode)
	{
		if (hasEnded)
			return;
		hasEnded = true;
		Console.Out.Flush();
		Console.Error.Flush();
		ending?.Invoke(exitCode);
		End(exitCode);
	}

	/// <summary>As .NET does it, without the lines of the call above.</summary>
	static void Report(Exception exception)
	{
		if (hasEnded)
			return;
		IEnumerable<string> lines = exception.ToString().Split('\n')
			.TakeWhile(line => !line.Contains(" System.Reflection.MethodBaseInvoker.") && !line.Contains(" InvokeStub_") && !line.Contains($" {typeof(ProgramLauncher).FullName}."));
		print(true, $"Unhandled exception. {string.Join('\n', lines)}\n");
	}

	sealed class PageWriter(bool isError) : TextWriter
	{
		public override Encoding Encoding => Encoding.UTF8;
		public override void Write(char value) => print(isError, value.ToString());
		public override void Write(char[] buffer, int index, int count) => print(isError, new string(buffer, index, count));
		public override void Write(string? value)
		{
			if (!string.IsNullOrEmpty(value))
				print(isError, value);
		}
		public override void WriteLine(string? value) => print(isError, value + "\n");
	}
}
