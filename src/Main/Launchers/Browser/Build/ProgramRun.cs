using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>What the debugger does otherwise than a plain run.</summary>
interface IProgramHost
{
	Assembly Load(string file);
	void Print(bool isError, string text);
	/// <summary>The program waits for input.</summary>
	void BeforeRead();
	void End(int exitCode);
}

/// <summary>
/// `dotnet Program.dll`: a console program. This assembly is loaded for one program only. The platform's part of this class gives the program what
/// it takes from its process, and ends it: in a browser with its worker, on the iPad within the IDE's process.
/// </summary>
static partial class ProgramRun
{
	/// <summary>Has the size of the terminal that shows the program, as 80x24; the same name as in Services/Terminal.cs.</summary>
	const string TerminalSize = "OPENDEVELOP_TERMINAL_SIZE";
	const int Aborted = 134, MissingFramework = 150;
	const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	static readonly BlockingCollection<string?> answers = [];
	static int run;
	static IProgramHost host = null!;

	public static bool HasTerminal { get; private set; }

	public static void Answer(string? text) => answers.Add(text);

	/// <summary>Comes before anything else here.</summary>
	/// <param name="host">Null for a run without the debugger.</param>
	public static void Connect(int id, IProgramHost? host = null)
	{
		run = id;
		ProgramRun.host = host ?? new PlainHost();
	}

	sealed class PlainHost : IProgramHost
	{
		public Assembly Load(string file) => LoadProgramFile(file);
		public void Print(bool isError, string text) => Worker.Send(run, isError ? RunMessage.Error : RunMessage.Output, text);
		public void BeforeRead() { }
		public void End(int exitCode) { }
	}

	public static void Run(string file, string[] arguments, string folder, string[] environment)
	{
		int exitCode;
		try {
			exitCode = Start(file, arguments, folder, environment);
		} catch (Exception e) {
			CheckEnd();
			host.Print(isError: true, e.Message + "\n");
			exitCode = Aborted;
		}
		End(exitCode);
	}

	/// <summary>Tells the IDE the exit code, after everything that was printed. Does not return.</summary>
	public static void End(int exitCode)
	{
		BeginEnd();
		host.End(exitCode);
		Worker.Send(run, RunMessage.Exit, exitCode.ToString());
		LeaveProcess();
	}

	static int Start(string file, string[] arguments, string folder, string[] environment)
	{
		if (!File.Exists(file)) {
			host.Print(isError: true, $"{file} does not exist.\n");
			return 1;
		}
		if (ReadRuntimeConfig(Path.ChangeExtension(file, ".runtimeconfig.json")) is { } missing) {
			host.Print(isError: true, $"{Path.GetFileName(file)} needs {missing}, which is not available {Here}. {Runs} run there.\n");
			return MissingFramework;
		}
		string home = Path.GetDirectoryName(file)!;
		SetHome(home);
		SetEnvironment(environment);
		Directory.CreateDirectory(folder);
		Directory.SetCurrentDirectory(folder);
		ConnectConsole();

		Assembly program = host.Load(file);
		SetProgram(program, file, arguments);
		return Call(FindMain(program), arguments);
	}

	static void SetEnvironment(string[] environment)
	{
		foreach (string variable in environment) {
			if (variable.IndexOf('=') is > 0 and var end)
				Environment.SetEnvironmentVariable(variable[..end], variable[(end + 1)..]);
		}
	}

	/// <summary>Sets the switches of the program's project.</summary>
	/// <returns>A framework that is missing here, or null.</returns>
	static string? ReadRuntimeConfig(string file)
	{
		if (!File.Exists(file))
			return null;
		using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
		JsonElement options = document.RootElement.GetProperty("runtimeOptions");
		IEnumerable<JsonElement> frameworks = options.TryGetProperty("frameworks", out JsonElement several) ? several.EnumerateArray()
			: options.TryGetProperty("framework", out JsonElement single) ? [single] : [];
		foreach (string? name in frameworks.Select(framework => framework.GetProperty("name").GetString())) {
			if (name != "Microsoft.NETCore.App" && !HasFramework(name!))
				return name;
		}
		if (options.TryGetProperty("configProperties", out JsonElement properties)) {
			foreach (JsonProperty property in properties.EnumerateObject())
				AppContext.SetData(property.Name, property.Value.ToString());
		}
		return null;
	}

	/// <summary>Runtime/Console, which this project is not compiled against.</summary>
	static void ConnectConsole()
	{
		int columns = 0, rows = 0;
		if (Environment.GetEnvironmentVariable(TerminalSize)?.Split('x') is [var width, var height]) {
			(columns, rows) = (int.Parse(width), int.Parse(height));
			Environment.SetEnvironmentVariable(TerminalSize, null);
			HasTerminal = true;
		}
		Action<bool, string> write = (isError, text) => {
			CheckEnd();
			host.Print(isError, text);
		};
		Func<bool, string?> read = isKey => {
			CheckEnd();
			host.BeforeRead();
			Worker.Send(run, isKey ? RunMessage.ReadsKey : RunMessage.ReadsLine, "");
			return answers.Take();
		};
		typeof(Console).Assembly.GetType("OpenDevelop.Launchers.Browser.ConsoleHost", throwOnError: true)!
			.GetMethod("Connect")!.Invoke(null, [write, read, columns, rows]);
	}

	static MethodInfo FindMain(Assembly program)
	{
		MethodInfo main = program.EntryPoint ?? throw new InvalidOperationException($"{program.Location} has no entry point.");
		// The compiler's wrapper of an asynchronous Main calls it. .NET's runtime for browsers lacks it.
		if (main.Name != "<Main>" || typeof(AsyncHelpers).GetMethod("HandleAsyncEntryPoint", [typeof(Task)]) != null)
			return main;
		return main.DeclaringType!.GetMethods(Any).First(method => method.Name is "Main" or "<Main>$" && typeof(Task).IsAssignableFrom(method.ReturnType));
	}

	static int Call(MethodInfo main, string[] arguments)
	{
		try {
			object? result = main.Invoke(null, BindingFlags.DoNotWrapExceptions, null, main.GetParameters().Length == 0 ? [] : [arguments], null);
			if (result is Task task) {
				task.GetAwaiter().GetResult();
				result = (task as Task<int>)?.Result;
			}
			return result as int? ?? ExitCode;
		} catch (Exception e) {
			Abort(e);
			return Aborted;
		}
	}

	/// <summary>Nobody has caught the exception. Does not return.</summary>
	static void Abort(object exception)
	{
		CheckEnd();
		// Without the lines of the call above.
		IEnumerable<string> lines = exception.ToString()!.Split('\n')
			.TakeWhile(line => !line.Contains(" InvokeStub_") && !line.Contains(" System.Reflection.MethodBaseInvoker.") && !line.Contains($" {typeof(ProgramRun).FullName}."));
		host.Print(isError: true, $"Unhandled exception. {string.Join('\n', lines)}\n");
		End(Aborted);
	}
}
