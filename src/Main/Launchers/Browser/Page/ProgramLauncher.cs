using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What runs in place of the IDE in a tab of its own (wwwroot/program.js), which uses the page's runtime once more: a WPF program that the
/// user has built. The page's OpenAvalon draws its windows, not the desktop's one beside the program.</summary>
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

	static bool hasEnded;

	/// <summary>Runs the program to its end, and does not return.</summary>
	public static Application Run()
	{
		int exitCode;
		try {
			exitCode = RunMain(Prepare());
		} catch (Exception e) {
			Report(e);
			exitCode = Aborted;
		}
		EndOnce(exitCode);
		throw new OperationCanceledException("The program has ended.");
	}

	static int RunMain(string[] commandLine)
	{
		string file = Path.GetFullPath(commandLine[0], Folder()), home = Path.GetDirectoryName(file)!;
		foreach (string variable in EnvironmentOfProgram()) {
			if (variable.IndexOf('=') is > 0 and var end)
				Environment.SetEnvironmentVariable(variable[..end], variable[(end + 1)..]);
		}
		Directory.CreateDirectory(Folder());
		Directory.SetCurrentDirectory(Folder());
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", home + "/");
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string library = Path.Combine(home, name.CultureName ?? "", name.Name + ".dll");
			return File.Exists(library) ? context.LoadFromAssemblyPath(library) : null;
		};
		Console.SetOut(new PageWriter(isError: false));
		Console.SetError(new PageWriter(isError: true));

		Assembly program = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
		MethodInfo main = program.EntryPoint ?? throw new InvalidOperationException($"{file} has no entry point.");
		// Its module initializer starts OpenAvalon for a desktop, unless something else is the program: here the page has started it.
		Assembly.SetEntryAssembly(typeof(ProgramLauncher).Assembly);
		RuntimeHelpers.RunModuleConstructor(program.ManifestModule.ModuleHandle);
		Assembly.SetEntryAssembly(program);
		typeof(Environment).GetMethod("SetCommandLineArgs", AllMembers, [typeof(string[])])?.Invoke(null, [(string[])[file, .. commandLine[1..]]]);
		AppDomain.CurrentDomain.ProcessExit += (_, _) => EndOnce(Environment.ExitCode); // Environment.Exit

		object? result = main.Invoke(null, BindingFlags.DoNotWrapExceptions, null, main.GetParameters().Length == 0 ? [] : [commandLine[1..]], null);
		int exitCode = result as int? ?? Environment.ExitCode;
		// Where the page owns the event loop, Application.Run may only show the window and return.
		return Application.Current is { } application && !application.Dispatcher.HasShutdownStarted ? WaitForEnd(application) : exitCode;
	}

	static int WaitForEnd(Application application)
	{
		int exitCode = 0;
		var frame = new DispatcherFrame();
		application.Exit += (_, e) => {
			exitCode = e.ApplicationExitCode;
			frame.Continue = false;
		};
		// The page's input calls the dispatcher without a frame below it, so nobody else would learn of an exception there. Later than the
		// program's own handlers, which may handle it.
		application.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => application.Dispatcher.UnhandledException += (_, e) => {
			if (e.Handled)
				return;
			Report(e.Exception);
			EndOnce(Aborted);
		});
		Dispatcher.PushFrame(frame);
		return exitCode;
	}

	static void EndOnce(int exitCode)
	{
		if (hasEnded)
			return;
		hasEnded = true;
		Console.Out.Flush();
		Console.Error.Flush();
		End(exitCode);
	}

	/// <summary>As .NET does it, without the lines of the call above.</summary>
	static void Report(Exception exception)
	{
		if (hasEnded)
			return;
		IEnumerable<string> lines = exception.ToString().Split('\n')
			.TakeWhile(line => !line.Contains(" System.Reflection.MethodBaseInvoker.") && !line.Contains(" InvokeStub_") && !line.Contains($" {typeof(ProgramLauncher).FullName}."));
		Print(isError: true, $"Unhandled exception. {string.Join('\n', lines)}\n");
	}

	sealed class PageWriter(bool isError) : TextWriter
	{
		public override Encoding Encoding => Encoding.UTF8;
		public override void Write(char value) => Print(isError, value.ToString());
		public override void Write(char[] buffer, int index, int count) => Print(isError, new string(buffer, index, count));
		public override void Write(string? value)
		{
			if (!string.IsNullOrEmpty(value))
				Print(isError, value);
		}
		public override void WriteLine(string? value) => Print(isError, value + "\n");
	}
}
