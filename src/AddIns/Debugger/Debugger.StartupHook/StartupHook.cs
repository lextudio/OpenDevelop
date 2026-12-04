using System;
using System.IO;
using System.Linq;

// DOTNET_STARTUP_HOOKS entry point: the runtime looks for a type literally named "StartupHook" in the global
// namespace with a static Initialize(), and calls it after the runtime is resumed and before Main.
internal class StartupHook
{
	internal const string SuspendVariable = "DOTNET_DefaultDiagnosticPortSuspend";
	internal const string StartupHooksVariable = "DOTNET_STARTUP_HOOKS";

	internal static void Initialize()
	{
		try {
			// The debugger has attached and resumed this process: the suspension was for it alone. Children must
			// not inherit it (Process.Start builds their environment from this process's managed copy).
			Environment.SetEnvironmentVariable(SuspendVariable, null);
			Environment.SetEnvironmentVariable(StartupHooksVariable,
				WithoutHook(Environment.GetEnvironmentVariable(StartupHooksVariable), typeof(StartupHook).Assembly.Location));
		} catch {
			// The program must run whatever happens here.
		}
	}

	/// <summary>The startup hook list without <paramref name="hookPath"/>, or null when nothing is left.</summary>
	internal static string WithoutHook(string hooks, string hookPath)
	{
		if (string.IsNullOrEmpty(hooks))
			return null;
		var rest = hooks.Split(Path.PathSeparator)
			.Where(entry => entry.Length > 0 && !string.Equals(entry, hookPath, StringComparison.OrdinalIgnoreCase))
			.ToArray();
		return rest.Length == 0 ? null : string.Join(Path.PathSeparator.ToString(), rest);
	}
}
