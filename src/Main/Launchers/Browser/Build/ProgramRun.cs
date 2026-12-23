using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>`dotnet Program.dll`: a console program in a worker of its own, which ends with it.</summary>
static class ProgramRun
{
	/// <summary>Has the size of the terminal that shows the program, as 80x24; the same name as in Services/Terminal.cs.</summary>
	const string TerminalSize = "OPENDEVELOP_TERMINAL_SIZE";
	const int Aborted = 134, MissingFramework = 150;
	const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	static readonly BlockingCollection<string?> answers = [];
	static int run;

	public static void Answer(string? text) => answers.Add(text);

	public static void Run(int id, string file, string[] arguments, string folder, string[] environment)
	{
		run = id;
		int exitCode;
		try {
			exitCode = Start(file, arguments, folder, environment);
		} catch (Exception e) {
			Write(isError: true, e.Message + "\n");
			exitCode = Aborted;
		}
		End(exitCode);
	}

	static void Write(bool isError, string text) => Worker.Send(run, isError ? RunMessage.Error : RunMessage.Output, text);

	/// <summary>Tells the page the exit code, after everything that was printed. The page ends this worker then.</summary>
	static void End(int exitCode)
	{
		Worker.Send(run, RunMessage.Exit, exitCode.ToString());
		// Nothing of the program may run on, nor the runtime end before the message is through.
		Thread.Sleep(Timeout.Infinite);
	}

	static int Start(string file, string[] arguments, string folder, string[] environment)
	{
		if (!File.Exists(file)) {
			Write(isError: true, $"{file} does not exist.\n");
			return 1;
		}
		if (ReadRuntimeConfig(Path.ChangeExtension(file, ".runtimeconfig.json")) is { } missing) {
			Write(isError: true, $"{Path.GetFileName(file)} needs {missing}, which a browser does not have. Only console programs run here.\n");
			return MissingFramework;
		}
		string home = Path.GetDirectoryName(file)!;
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", home + "/");
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string path = Path.Combine(home, name.CultureName ?? "", name.Name + ".dll");
			return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
		};
		SetEnvironment(environment);
		Directory.CreateDirectory(folder);
		Directory.SetCurrentDirectory(folder);
		ConnectConsole();

		Assembly program = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
		Assembly.SetEntryAssembly(program);
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Abort(e.ExceptionObject);
		AppDomain.CurrentDomain.ProcessExit += (_, _) => End(Environment.ExitCode); // Environment.Exit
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
			if (name != "Microsoft.NETCore.App")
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
		}
		Func<bool, string?> read = isKey => {
			Worker.Send(run, isKey ? RunMessage.ReadsKey : RunMessage.ReadsLine, "");
			return answers.Take();
		};
		typeof(Console).Assembly.GetType("OpenDevelop.Launchers.Browser.ConsoleHost", throwOnError: true)!
			.GetMethod("Connect")!.Invoke(null, [(Action<bool, string>)Write, read, columns, rows]);
	}

	static MethodInfo FindMain(Assembly program)
	{
		MethodInfo main = program.EntryPoint ?? throw new InvalidOperationException($"{program.Location} has no entry point.");
		if (main.Name != "<Main>")
			return main;
		// The compiler's wrapper of an asynchronous Main calls AsyncHelpers.HandleAsyncEntryPoint, which .NET's runtime for browsers lacks.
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
			return result as int? ?? Environment.ExitCode;
		} catch (Exception e) {
			Abort(e);
			return Aborted;
		}
	}

	static void Abort(object exception)
	{
		// Without the lines of the call above.
		IEnumerable<string> lines = exception.ToString()!.Split('\n').TakeWhile(line => !line.Contains(" System.Reflection.MethodBaseInvoker."));
		Write(isError: true, $"Unhandled exception. {string.Join('\n', lines)}\n");
		End(Aborted);
	}
}
