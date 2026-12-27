using System.Reflection;
using System.Text.RegularExpressions;

namespace OpenDevelop.Launchers.Build;

/// <summary>Runs a compiler of the SDK's Roslyn folder, where this assembly lies too, through its entry point.</summary>
static class InProcessCompiler
{
	/// <param name="program">csc.dll or vbc.dll.</param>
	/// <param name="commands">The contents of the response file.</param>
	/// <param name="log">Gets the output, line by line.</param>
	public static int Run(string program, string commands, Action<string> log)
	{
		string response = Path.GetTempFileName();
		var output = new StringWriter();
		TextWriter console = Console.Out;
		try {
			// /utf8output sets the encoding of a console, which there is none of.
			commands = commands.Replace("/utf8output", "");
			// MSBuild asks for the language that it has itself. A browser's .NET knows no languages, and the compiler warns of every name (CS2038).
			if (OperatingSystem.IsBrowser())
				commands = Regex.Replace(commands, "/preferreduilang:\\S+", "");
			File.WriteAllText(response, commands);
			var compiler = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(typeof(InProcessCompiler).Assembly.Location)!, "bincore", program));
			Console.SetOut(output);
			int Compile() => (int)compiler.EntryPoint!.Invoke(null, [new[] { "/noconfig", "/nologo", "@" + response }])!;
			try {
				return Compile();
			} catch (TargetInvocationException) {
				// .NET 11.0.1's interpreter, with threads, now and then gets a method wrong while it optimizes it: about one new worker of
				// the browser in 30 failed once so, always in reading references. An error of the compiler itself comes again.
				output.GetStringBuilder().Clear();
				return Compile();
			}
		} finally {
			Console.SetOut(console);
			File.Delete(response);
			// Empty lines between others too: Vbc reads a message that spans several.
			string text = output.ToString().TrimEnd('\r', '\n');
			foreach (string line in text.Length > 0 ? text.Split('\n') : [])
				log(line.TrimEnd('\r'));
		}
	}
}
