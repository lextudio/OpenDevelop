using System.Collections;
using System.Reflection;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>`dotnet build`, `restore`, `clean` and `msbuild`: the command line of the SDK's MSBuild, in this process.</summary>
static class DotnetCommand
{
	const string Home = "/home";

	/// <summary>MSBuild's program class, once it has run.</summary>
	static Type? msbuild;

	public static int Run(string folder, string[] arguments, string[] environment, TextWriter output, TextWriter error)
	{
		switch (arguments.FirstOrDefault()) {
			case "--version":
				output.WriteLine(SdkFolder.Version);
				return 0;
			case "--list-sdks":
				output.WriteLine($"{SdkFolder.Version} [{Path.GetDirectoryName(SdkFolder.Path)}]");
				return 0;
			case "build" or "msbuild" or "restore" or "clean":
				SetEnvironment(environment);
				Directory.CreateDirectory(folder);
				Directory.SetCurrentDirectory(folder);
				try {
					arguments = WithFullPath(arguments, folder);
				} catch (IOException e) {
					error.WriteLine("MSBUILD : error " + e.Message);
					return 1;
				}
				return RunMSBuild([.. CommandLine(arguments[0], arguments[1..])], output, error);
			default:
				error.WriteLine($"dotnet {string.Join(' ', arguments)}: not available in a browser");
				return 1;
		}
	}

	/// <summary>Names the project by its full path. MSBuild asks the system's C library about any other, and there is none.</summary>
	static string[] WithFullPath(string[] arguments, string folder)
	{
		int place = Array.FindIndex(arguments, 1, argument => argument is not ("" or ['-' or '@', ..]) && (argument[0] != '/' || Path.Exists(argument)));
		string project = Path.GetFullPath(place < 0 ? "." : arguments[place], folder);
		if (Directory.Exists(project))
			project = FindProject(project);
		return place < 0 ? [.. arguments, project] : [.. arguments[..place], project, .. arguments[(place + 1)..]];
	}

	/// <summary>By MSBuild's rules: the only project or solution, or a solution beside its only project of the same name.</summary>
	static string FindProject(string folder)
	{
		string[] files = Directory.GetFiles(folder);
		string[] solutions = [.. files.Where(file => Path.GetExtension(file).ToLowerInvariant() is ".sln" or ".slnx")];
		string[] projects = [.. files.Where(file => Path.GetExtension(file).EndsWith("proj", StringComparison.OrdinalIgnoreCase))];
		return (solutions, projects) switch {
			([], []) => throw new IOException($"MSB1003: Specify a project or solution file. The folder {folder} does not contain a project or solution file."),
			([var solution], []) => solution,
			([], [var project]) => project,
			([var solution], [var project]) when Path.GetFileNameWithoutExtension(solution) == Path.GetFileNameWithoutExtension(project) => solution,
			_ => throw new IOException($"MSB1011: Specify which project or solution file to use because the folder {folder} contains more than one project or solution file."),
		};
	}

	static IEnumerable<string> CommandLine(string command, string[] arguments)
	{
		// One process that starts no others, and writes plain text.
		foreach (string option in (string[])["-m:1", "-nodeReuse:false", "-tl:off", "-v:m", "-clp:DisableConsoleColor"])
			yield return option;
		if (command == "restore")
			yield return "-t:Restore";
		if (command == "clean")
			yield return "-t:Clean";
		if (command == "build" && !arguments.Contains("--no-restore"))
			yield return "-restore";
		foreach (string argument in arguments) {
			if (argument == "--no-incremental")
				yield return "-t:Rebuild"; // MSBuild does not know the option of dotnet build.
			else if (argument != "--no-restore" && !argument.StartsWith("-m:") && !argument.StartsWith("-nodeReuse"))
				yield return argument;
		}
	}

	/// <summary>Gives this process the environment of the run and nothing of the run before.</summary>
	static void SetEnvironment(string[] environment)
	{
		var wanted = new Dictionary<string, string>();
		foreach (string variable in environment) {
			if (variable.IndexOf('=') is > 0 and var end)
				wanted[variable[..end]] = variable[(end + 1)..];
		}
		wanted.Remove("MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET"); // The resolver of the IDE's add-ins is in the page's files only.
		wanted["DOTNET_ROOT"] = SdkFolder.Dotnet;
		wanted["DOTNET_HOST_PATH"] = SdkFolder.Dotnet + "/dotnet";
		wanted["DOTNET_CLI_HOME"] = wanted["HOME"] = Home;
		wanted["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
		wanted["NUGET_PACKAGES"] = Home + "/.nuget/packages";
		wanted["MSBUILD_EXE_PATH"] = SdkFolder.Path + "/MSBuild.dll";
		wanted["MSBuildExtensionsPath"] = SdkFolder.Path + "/";
		wanted["MSBuildSDKsPath"] = SdkFolder.Path + "/Sdks";
		wanted["MSBuildEnableWorkloadResolver"] = "false";
		wanted["MSBUILDDISABLENODEREUSE"] = "1";
		wanted["MSBUILDSINGLELOADCONTEXT"] = "1";
		foreach (DictionaryEntry old in Environment.GetEnvironmentVariables()) {
			if (!wanted.ContainsKey((string)old.Key))
				Environment.SetEnvironmentVariable((string)old.Key, null);
		}
		foreach (var (name, value) in wanted)
			Environment.SetEnvironmentVariable(name, value);
		Directory.CreateDirectory(Home);
	}

	static int RunMSBuild(string[] commandLine, TextWriter output, TextWriter error)
	{
		const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
		TextWriter oldOutput = Console.Out, oldError = Console.Error;
		Console.SetOut(output);
		Console.SetError(error);
		try {
			if (msbuild == null) {
				msbuild = Assembly.LoadFrom(SdkFolder.Path + "/MSBuild.dll").GetType("Microsoft.Build.CommandLine.MSBuildApp", throwOnError: true)!;
			} else {
				msbuild.GetMethod("ResetBuildState", Any)!.Invoke(null, null);
			}
			return (int)msbuild.GetMethod("Main", Any)!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [commandLine], null)!;
		} finally {
			Console.SetOut(oldOutput);
			Console.SetError(oldError);
		}
	}
}
