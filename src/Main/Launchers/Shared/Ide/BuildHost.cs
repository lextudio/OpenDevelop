using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

namespace OpenDevelop.Launchers.Ide;

/// <summary>
/// Does the work of `dotnet` in this process: build, restore, clean and msbuild run the command line of the packed SDK's MSBuild here, one
/// at a time, since it uses the folder and the environment of the process.
/// </summary>
public static class BuildHost
{
	const BindingFlags AllMembers = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	/// <summary>The folder and the environment are those of the process: one build has them, or one program that runs in it.</summary>
	static readonly SemaphoreSlim turn = new(1);
	static volatile Func<string>? runningProgram;
	static string sdk = "";
	static Type? msbuild;

	static void Log(string text) => Console.WriteLine("[build] " + text);

	internal static string SocketPath(string files) => Path.Combine(WorkerProtocol.SocketFolder(files), "build");

	/// <summary>Serves the package's program from a process of its own.</summary>
	/// <param name="files">The application's folder, with the packed SDK in "dotnet".</param>
	public static void Run(string files)
	{
		UseSdk(Path.Combine(files, "dotnet"));
		using var listener = WorkerProtocol.Listen(SocketPath(files));
		while (true)
			Serve(new NetworkStream(listener.Accept(), ownsSocket: true));
	}

	/// <summary>Names the packed SDK, whose assemblies this process loads from now on. Once, before <see cref="Serve"/>.</summary>
	public static void UseSdk(string dotnet)
	{
		sdk = Directory.GetDirectories(Path.Combine(dotnet, "sdk")).Single();
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string file = Path.Combine(sdk, name.Name + ".dll");
			return File.Exists(file) ? Load(context, file) : null;
		};
	}

	/// <summary>Takes one command over the channel of <see cref="WorkerProtocol"/>, and returns at once.</summary>
	// MSBuild needs more stack than a phone's system gives a thread.
	public static void Serve(Stream client) => new Thread(() => Work(client), 16 << 20) { IsBackground = true, Name = "dotnet" }.Start();

	/// <summary>The package can hold an older version of an SDK assembly; then the SDK's one has to live beside it.</summary>
	static Assembly Load(AssemblyLoadContext context, string file)
	{
		try {
			return context.LoadFromAssemblyPath(file);
		} catch (FileLoadException) {
			return Assembly.LoadFile(file);
		}
	}

	static void Work(Stream client)
	{
		try {
			using var program = new WorkerProtocol(client);
			if (!turn.Wait(0)) {
				if (runningProgram?.Invoke() is { } name)
					program.Error.WriteLine($"Waits until '{name}' has ended.");
				turn.Wait(program.Gone);
			}
			try {
				program.Gone.ThrowIfCancellationRequested();
				var clock = Stopwatch.StartNew();
				int code = Execute(program);
				Log($"{string.Join(' ', program.Arguments)}: exit {code} in {clock.ElapsedMilliseconds} ms{(program.Gone.IsCancellationRequested ? ", cancelled" : "")}");
				program.SendExitCode(code);
			} finally {
				turn.Release();
			}
		} catch (OperationCanceledException) {
			// Before its turn.
		} catch (Exception ex) when (ex is IOException or ObjectDisposedException) {
			Log("the program has ended: " + ex.Message);
		} catch (Exception ex) {
			Log(ex.ToString());
		}
	}

	/// <summary>Waits for the end of a build, and keeps the next one waiting until the result is disposed.</summary>
	/// <param name="program">Gives its name.</param>
	internal static ProgramTurn TakeTurn(Func<string> program, CancellationToken cancel)
	{
		turn.Wait(cancel);
		runningProgram = program;
		return new ProgramTurn();
	}

	/// <summary>Puts the folder and the environment back at its end.</summary>
	internal sealed class ProgramTurn : IDisposable
	{
		readonly string folder = Directory.GetCurrentDirectory();
		readonly IDictionary environment = Environment.GetEnvironmentVariables();
		int isOver;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref isOver, 1) != 0)
				return;
			foreach (string name in Environment.GetEnvironmentVariables().Keys)
				if (!environment.Contains(name))
					Environment.SetEnvironmentVariable(name, null);
			foreach (DictionaryEntry variable in environment)
				Environment.SetEnvironmentVariable((string)variable.Key, (string?)variable.Value);
			Directory.SetCurrentDirectory(folder);
			runningProgram = null;
			turn.Release();
		}
	}

	static int Execute(WorkerProtocol program)
	{
		string verb = program.Arguments.FirstOrDefault("");
		switch (verb) {
			case "--version":
				program.Output.WriteLine(Path.GetFileName(sdk));
				return 0;
			case "--list-sdks":
				program.Output.WriteLine($"{Path.GetFileName(sdk)} [{Path.GetDirectoryName(sdk)}]");
				return 0;
		}
		if (CreateCommandLine(program.Arguments) is not { } commandLine) {
			program.Error.WriteLine($"dotnet {string.Join(' ', program.Arguments)}: not available on this device");
			return 1;
		}
		TakeEnvironment(program);
		TakeSignatureCheck();
		TextWriter output = Console.Out, error = Console.Error;
		try {
			Console.SetOut(program.Output);
			Console.SetError(program.Error);
			return RunMSBuild(commandLine, program.Gone);
		} catch (TargetInvocationException ex) {
			program.Error.WriteLine(ex.InnerException);
			return 1;
		} finally {
			Console.SetOut(output);
			Console.SetError(error);
		}
	}

	/// <summary>What the dotnet command makes of its verbs, or null for one that is not here.</summary>
	internal static string[]? CreateCommandLine(string[] arguments)
	{
		string? target = arguments.FirstOrDefault() switch { "build" or "msbuild" => "", "restore" => "Restore", "clean" => "Clean", _ => null };
		if (target == null)
			return null;
		// One node: others would be processes.
		List<string> line = ["-nodeReuse:false", "-tl:off", "-m:1", "-v:m", "-clp:DisableConsoleColor"];
		if (target != "")
			line.Add("-t:" + target);
		if (arguments[0] == "build" && !arguments.Contains("--no-restore"))
			line.Add("-restore");
		// The IDE's Rebuild. MSBuild does not know the dotnet command's option, only the target.
		if (arguments[0] == "build" && arguments.Contains("--no-incremental"))
			line.Add("-t:Rebuild");
		line.AddRange(arguments.Skip(1).Where(argument => argument is not ("--no-restore" or "--no-incremental") && !argument.StartsWith("-m:") && !argument.StartsWith("-nodeReuse")));
		return [.. line];
	}

	static void TakeEnvironment(WorkerProtocol program)
	{
		foreach (string name in Environment.GetEnvironmentVariables().Keys)
			if (!program.Environment.ContainsKey(name))
				Environment.SetEnvironmentVariable(name, null);
		foreach (var (name, value) in program.Environment)
			Environment.SetEnvironmentVariable(name, value);
		Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", Path.Combine(sdk, "MSBuild.dll"));
		Environment.SetEnvironmentVariable("MSBuildExtensionsPath", sdk + "/");
		Environment.SetEnvironmentVariable("MSBuildSDKsPath", Path.Combine(sdk, "Sdks"));
		Environment.SetEnvironmentVariable("MSBuildEnableWorkloadResolver", "false");
		Environment.SetEnvironmentVariable("MSBUILDDISABLENODEREUSE", "1");
		Environment.SetEnvironmentVariable("DOTNET_CLI_HOME", program.Environment.GetValueOrDefault("HOME", ""));
		// MSBuild's own load contexts use AssemblyDependencyResolver, which phones do not have.
		Environment.SetEnvironmentVariable("MSBUILDSINGLELOADCONTEXT", "1");
		Directory.SetCurrentDirectory(program.Folder);
	}

	/// <summary>
	/// NuGet heeds DOTNET_NUGET_SIGNATURE_VERIFICATION on Linux and macOS only. On other systems it always checks the signatures of packages,
	/// unless it runs on Mono, so that is what it is told when the user does not want the check.
	/// </summary>
	static void TakeSignatureCheck()
	{
		bool skipped = string.Equals(Environment.GetEnvironmentVariable("DOTNET_NUGET_SIGNATURE_VERIFICATION"), "false", StringComparison.OrdinalIgnoreCase);
		var mono = Assembly.Load("NuGet.Common").GetType("NuGet.Common.RuntimeEnvironmentHelper")?.GetField("_isMono", AllMembers);
		if (mono?.FieldType == typeof(Lazy<bool>))
			mono.SetValue(null, new Lazy<bool>(() => skipped));
		else if (skipped)
			Log("NuGet has changed: it checks the signatures of packages against the user's choice.");
	}

	static int RunMSBuild(string[] commandLine, CancellationToken cancel)
	{
		if (msbuild == null) {
			PrepareConsole();
			msbuild = Assembly.LoadFrom(Path.Combine(sdk, "MSBuild.dll")).GetType("Microsoft.Build.CommandLine.MSBuildApp", throwOnError: true)!;
		} else {
			msbuild.GetMethod("ResetBuildState", AllMembers)?.Invoke(null, null);
		}
		// Not MSBuild's handler of Ctrl+C: it sets a flag for good, and every later build here would end at once. Repeated, because
		// before the restore, and between it and the build, there is nothing to cancel.
		object manager = Assembly.Load("Microsoft.Build").GetType("Microsoft.Build.Execution.BuildManager", throwOnError: true)!.GetProperty("DefaultBuildManager")!.GetValue(null)!;
		var cancelAll = manager.GetType().GetMethod("CancelAllSubmissions")!;
		using var timer = new Timer(_ => {
			if (!cancel.IsCancellationRequested)
				return;
			try {
				cancelAll.Invoke(manager, null);
			} catch (TargetInvocationException) {
				// It ended meanwhile.
			}
		}, null, 100, 100);
		return (int)msbuild.GetMethod("Main", AllMembers)!.Invoke(null, [commandLine])!;
	}

	/// <summary>
	/// A phone has no console: asked for its encoding, the size of its screen or Ctrl+C, the runtime throws. It does not ask when it has the
	/// answers already, so they are put into its private fields.
	/// </summary>
	static void PrepareConsole()
	{
		int answers = 0;
		foreach (var field in typeof(Console).GetFields(AllMembers)) {
			if (field.FieldType == typeof(Encoding)) {
				Answer(field, new UTF8Encoding(false));
			} else if (field.FieldType == typeof(StrongBox<bool>)) {
				Answer(field, new StrongBox<bool>(true)); // "is redirected"
			} else if (field.FieldType == typeof(PosixSignalRegistration)) {
				object none = RuntimeHelpers.GetUninitializedObject(field.FieldType);
				GC.SuppressFinalize(none);
				Answer(field, none);
			}
		}
		if (answers < 5)
			Log($"the runtime's Console has changed: {answers} of its fields are known. Builds may fail.");
		// The registration is given up with the last handler.
		Console.CancelKeyPress += (_, _) => { };

		void Answer(FieldInfo field, object value)
		{
			field.SetValue(null, value);
			answers++;
		}
	}
}
