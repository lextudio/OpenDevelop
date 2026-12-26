using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;

namespace OpenDevelop.Launchers.Build;

/// <summary>
/// The SDK's Exec task, which runs a .NET program ("dotnet" "tool.dll" arguments) in this process, as a page can start none. OpenAvalon.Sdk has such
/// a program make F# of the XAML of an F# project.
/// </summary>
public sealed class Exec : Microsoft.Build.Tasks.Exec
{
	/// <summary>The programs that have run, by their path: a project's build runs the same one twice.</summary>
	static readonly Dictionary<string, Assembly> programs = [];

	public override bool Execute()
	{
		string[] words = [.. Regex.Matches(Command, """
			"([^"]*)"|[^\s"]+
			""").Select(word => word.Groups[1].Success ? word.Groups[1].Value : word.Value)];
		if (words.Length < 2 || Path.GetFileNameWithoutExtension(words[0]) != "dotnet" || !words[1].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			return base.Execute();
		int exitCode = Run(Path.GetFullPath(words[1]), words[2..]);
		if (exitCode != 0 && !Log.HasLoggedErrors)
			Log.LogError(null, "MSB3073", null, null, 0, 0, 0, 0, "{0}", $"The command \"{Command}\" exited with code {exitCode}.");
		return !Log.HasLoggedErrors;
	}

	int Run(string path, string[] arguments)
	{
		if (!programs.TryGetValue(path, out Assembly? program))
			programs[path] = program = new Program(path).LoadFromAssemblyPath(path);
		var output = new StringWriter();
		TextWriter console = Console.Out, errors = Console.Error;
		Console.SetOut(output);
		Console.SetError(output);
		try {
			return program.EntryPoint!.Invoke(null, [arguments]) as int? ?? 0;
		} catch (TargetInvocationException e) {
			Log.LogErrorFromException(e.InnerException!, showStackTrace: true);
			return 1;
		} finally {
			Console.SetOut(console);
			Console.SetError(errors);
			foreach (string line in output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
				Log.LogMessageFromText(line.TrimEnd('\r'), MessageImportance.High);
		}
	}

	/// <summary>Gives a program the libraries of its own folder, which may be other versions than those of MSBuild and the compilers.</summary>
	sealed class Program(string path) : AssemblyLoadContext($"Exec {path}")
	{
		readonly string folder = Path.GetDirectoryName(path)!;

		protected override Assembly? Load(AssemblyName name)
		{
			string file = Path.Combine(folder, name.Name + ".dll");
			return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
		}
	}
}
