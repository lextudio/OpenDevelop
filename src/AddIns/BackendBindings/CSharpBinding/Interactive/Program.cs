using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.CSharpInteractive;

/// <summary>
/// <c>dotnet OpenDevelop.CSharpInteractive.dll &lt;folder with Roslyn&gt;</c>. This process only starts the session again when that ends
/// with <see cref="StartAgain"/> or <see cref="StartEmpty"/>: code that does not stop can be ended with its process only.
/// </summary>
static class Program
{
	internal const int StartAgain = 75;
	/// <summary>Without the default usings.</summary>
	internal const int StartEmpty = 76;
	const string SessionArgument = "--session", NoConfig = "noconfig";

	static int Main(string[] args)
	{
		if (args is [SessionArgument, var roslyn, ..]) {
			AssemblyLoadContext.Default.Resolving += (context, name) => {
				string file = Path.Combine(roslyn, name.CultureName ?? "", name.Name + ".dll");
				return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
			};
			return Session.Run(greets: args.Length == 2, withUsings: args is not [.., NoConfig]);
		}
		if (args is not [var folder]) {
			Console.Error.WriteLine("The folder with Roslyn's assemblies is missing.");
			return 1;
		}
		Console.CancelKeyPress += (_, e) => e.Cancel = true; // The session decides.
		// The same .NET as this process, which the IDE chose.
		string runtime = Path.GetFileName(Path.GetDirectoryName(typeof(object).Assembly.Location))!;
		for (string[] again = []; ;) {
			using var session = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["exec", "--fx-version", runtime, Assembly.GetExecutingAssembly().Location, SessionArgument, folder, .. again]))!;
			session.WaitForExit();
			if (session.ExitCode is not (StartAgain or StartEmpty))
				return session.ExitCode;
			again = [session.ExitCode == StartEmpty ? NoConfig : "again"];
		}
	}
}
