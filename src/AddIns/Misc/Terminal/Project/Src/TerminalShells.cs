using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;

namespace OpenDevelop.Terminal
{
	/// <summary>The shells a new terminal can run and the user's default.</summary>
	static class TerminalShells
	{
		static ITerminalProcessStarter Registered => SD.Services.GetService(typeof(ITerminalProcessStarter)) as ITerminalProcessStarter;

		/// <summary>What starts a terminal's program: the registered starter, or processes of this machine.</summary>
		public static ITerminalProcessStarter Starter => Registered ?? PortaPtyStarter.Instance;

		public static bool Exists(string shell) => Registered is { } starter ? starter.Shells.Contains(shell) : File.Exists(shell);

		/// <summary>The explicitly chosen shell, or "" for the login shell.</summary>
		public static string Stored => TerminalSettings.DefaultShell;

		public static string Default {
			get {
				var chosen = TerminalSettings.DefaultShell;
				return !string.IsNullOrEmpty(chosen) && Exists(chosen) ? chosen : Detect().FirstOrDefault() ?? FallbackShell();
			}
			set => TerminalSettings.DefaultShell = value;
		}

		static string FallbackShell()
			=> OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : "/bin/sh";

		/// <summary>The shells to offer, the default one first.</summary>
		public static IReadOnlyList<string> Detect() => Starter.Shells;

		/// <summary>Full paths of the shells installed on this machine, the login shell ($SHELL / ComSpec) first.</summary>
		internal static IReadOnlyList<string> DetectInstalled()
		{
			var found = new List<string>();
			void Add(string path)
			{
				if (!string.IsNullOrEmpty(path) && File.Exists(path) && !found.Contains(path, StringComparer.OrdinalIgnoreCase))
					found.Add(path);
			}

			if (OperatingSystem.IsWindows()) {
				var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
				var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
				Add(Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"));
				Add(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"));
				Add(Environment.GetEnvironmentVariable("ComSpec"));
				Add(Path.Combine(programFiles, "Git", "bin", "bash.exe"));
				Add(Path.Combine(system, "wsl.exe"));
			} else {
				Add(Environment.GetEnvironmentVariable("SHELL"));
				try {
					foreach (var line in File.ReadAllLines("/etc/shells")) {
						var entry = line.Trim();
						if (entry.StartsWith("/", StringComparison.Ordinal))
							Add(entry);
					}
				} catch (IOException) {
				}
			}
			return found;
		}

		public static string DisplayName(string path) => Path.GetFileNameWithoutExtension(path);
	}
}
