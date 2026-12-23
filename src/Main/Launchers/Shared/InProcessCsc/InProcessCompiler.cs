using System.Reflection;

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
			File.WriteAllText(response, commands.Replace("/utf8output", ""));
			var compiler = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(typeof(InProcessCompiler).Assembly.Location)!, "bincore", program));
			Console.SetOut(output);
			return (int)compiler.EntryPoint!.Invoke(null, [new[] { "/noconfig", "/nologo", "@" + response }])!;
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
