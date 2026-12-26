#nullable disable
using System.IO;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// The command line of cmd.exe, which does not read its own by the rules of other programs: a switch in quotes is none,
	/// and what follows /c is the command as it stands.
	/// </summary>
	static class CmdCommandLine
	{
		/// <summary>Whether <paramref name="arguments"/> have to be written for cmd.exe: it is started with a /c or /k.</summary>
		public static bool Applies(string executable, IReadOnlyList<string> arguments)
			=> arguments != null && CommandSwitch(arguments) >= 0
				&& Path.GetFileName((executable ?? "").Replace('\\', '/')).ToLowerInvariant() is "cmd.exe" or "cmd";

		/// <summary>
		/// The parts to join with spaces. A single argument after /c is a whole command line and stays as it is; several are a
		/// program and its arguments, of which those with a space are quoted. /s makes cmd.exe take away exactly the outer quotes.
		/// </summary>
		public static string[] Write(IReadOnlyList<string> arguments)
		{
			int command = CommandSwitch(arguments);
			var parts = arguments.Take(command).Where(a => !a.Equals("/s", StringComparison.OrdinalIgnoreCase)).ToList();
			parts.Add("/s");
			parts.Add(arguments[command]);
			var rest = arguments.Skip(command + 1).ToArray();
			if (rest.Length > 0)
				parts.Add("\"" + (rest.Length == 1 ? rest[0] : string.Join(" ", rest.Select(Quote))) + "\"");
			return parts.ToArray();
		}

		static int CommandSwitch(IReadOnlyList<string> arguments)
		{
			for (int i = 0; i < arguments.Count && arguments[i].StartsWith('/'); i++) {
				if (arguments[i].Equals("/c", StringComparison.OrdinalIgnoreCase) || arguments[i].Equals("/k", StringComparison.OrdinalIgnoreCase))
					return i;
			}
			return -1;
		}

		static string Quote(string argument)
			=> argument.Length == 0 || (argument.AsSpan().IndexOfAny(" \t&|<>^()") >= 0 && !argument.StartsWith('"')) ? "\"" + argument + "\"" : argument;
	}
}
