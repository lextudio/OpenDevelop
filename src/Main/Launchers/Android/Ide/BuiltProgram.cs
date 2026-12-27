using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Loads a program the user has built and calls its Main, as the `dotnet` program does.</summary>
static class BuiltProgram
{
	const BindingFlags AllMembers = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	/// <summary>The exit code of a program that an exception has ended.</summary>
	public const int Aborted = 134;

	/// <summary>Whether the program shows windows, of WPF or Windows Forms.</summary>
	public static bool HasWindows(string file) => References(file, "PresentationFramework", "System.Windows.Forms");

	/// <summary>Whether the program is one of Windows Forms, and not one of WPF that also has forms.</summary>
	public static bool IsForms(Assembly program) => !IsApplication(program.EntryPoint?.DeclaringType) && References(program.Location, "System.Windows.Forms");

	static bool References(string file, params string[] names)
	{
		using var image = new PEReader(File.OpenRead(file));
		var metadata = image.GetMetadataReader();
		return metadata.AssemblyReferences.Any(reference => names.Contains(metadata.GetString(metadata.GetAssemblyReference(reference).Name)));
	}

	/// <summary>Gives this process the environment and folder of the `dotnet` that waits for the program.</summary>
	public static void TakeEnvironment(WorkerProtocol program, string file)
	{
		foreach (var (name, value) in program.Environment)
			Environment.SetEnvironmentVariable(name, value);
		Directory.SetCurrentDirectory(program.Folder);
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.GetDirectoryName(file) + "/");
	}

	/// <summary>Runs a program without windows and returns its exit code.</summary>
	/// <param name="files">The folder of the unpacked files.</param>
	public static int CallInConsole(string file, string[] arguments, ProgramConsole console, string files)
	{
		string consoleFile = Path.Combine(files, "program", "System.Console.dll"), aspNetCore = Path.Combine(files, "dotnet/shared/Microsoft.AspNetCore.App");
		var context = new ConsoleContext([Path.GetDirectoryName(file)!, .. Directory.Exists(aspNetCore) ? Directory.GetDirectories(aspNetCore) : []], consoleFile);
		console.Connect(context.LoadFromAssemblyPath(consoleFile));
		Assembly program = context.LoadFromAssemblyPath(file);
		SetEntry(program, file, arguments);
		return Call(program, arguments);
	}

	/// <summary>Makes an assembly the process's program, whose path and arguments the framework gives to whoever asks.</summary>
	public static void SetEntry(Assembly program, string file, string[] arguments)
	{
		Assembly.SetEntryAssembly(program);
		typeof(Environment).GetMethod("SetCommandLineArgs", AllMembers, [typeof(string[])])?.Invoke(null, [(string[])[file, .. arguments]]);
	}

	/// <summary>Calls Main on a thread of its own and waits for its end. Nothing catches an exception, which goes to the handler of the process, and
	/// Main is not called by reflection: so a debugger stops where the exception is thrown.</summary>
	public static int Call(Assembly program, string[] arguments)
	{
		int code = 0;
		var thread = new Thread(() => code = CallHere(program, arguments), 16 << 20); // As much as a desktop gives the main thread, and more.
		thread.Start();
		thread.Join();
		return code;
	}

	/// <summary>Like <see cref="Call"/>, on the caller's thread.</summary>
	public static int CallHere(Assembly program, string[] arguments)
	{
		MethodInfo main = program.EntryPoint ?? throw new InvalidOperationException($"{program.Location} has no entry point.");
		switch (main.ReturnType == typeof(int), main.GetParameters().Length == 0) {
			case (true, true):
				return main.CreateDelegate<Func<int>>()();
			case (true, false):
				return main.CreateDelegate<Func<string[], int>>()(arguments);
			case (false, true):
				main.CreateDelegate<Action>()();
				break;
			default:
				main.CreateDelegate<Action<string[]>>()(arguments);
				break;
		}
		return Environment.ExitCode;
	}

	/// <summary>Writes what .NET writes about an exception that nobody handles, without the lines of <see cref="Call"/>.</summary>
	public static void Report(object exception, TextWriter error)
	{
		error.WriteLine("Unhandled exception. " + string.Join('\n', exception.ToString()!.Split('\n')
			.TakeWhile(line => !line.Contains($" {typeof(BuiltProgram).FullName}."))));
		error.Flush();
	}

	/// <summary>The program's application object, which its generated Main would create. It is not running yet.</summary>
	public static object CreateApplication(Assembly program)
	{
		Type type = program.EntryPoint?.DeclaringType is { } main && IsApplication(main) ? main
			: throw new NotSupportedException("Only a WPF program whose Main is made from its App.xaml can run here.");
		object application = Activator.CreateInstance(type, nonPublic: true)!;
		type.GetMethod("InitializeComponent", AllMembers, [])?.Invoke(application, BindingFlags.DoNotWrapExceptions, null, null, null);
		return application;
	}

	static bool IsApplication(Type? type)
	{
		for (Type? parent = type?.BaseType; parent != null; parent = parent.BaseType)
			if (parent.FullName == "System.Windows.Application")
				return true;
		return false;
	}

	/// <summary>A console program and its libraries. The platform's own console refuses colors, positions and keys, so the program gets another one.</summary>
	/// <param name="folders">Where its libraries are: its own folder, then those of frameworks that the package does not have.</param>
	public sealed class ConsoleContext(string[] folders, string consoleFile) : AssemblyLoadContext("program", isCollectible: false)
	{
		protected override Assembly? Load(AssemblyName name)
		{
			if (name.Name == "System.Console")
				return LoadFromAssemblyPath(consoleFile);
			// The framework comes from the package; its answer comes first, so that a library here cannot replace it.
			try {
				return Default.LoadFromAssemblyName(name);
			} catch (IOException) {
				string? file = folders.Select(folder => Path.Combine(folder, name.CultureName ?? "", name.Name + ".dll")).FirstOrDefault(File.Exists);
				return file == null ? null : LoadFromAssemblyPath(file);
			}
		}
	}
}
