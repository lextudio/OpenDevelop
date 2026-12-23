using System.Globalization;

namespace OpenDevelop.Launchers.Browser;

sealed record FileCommand(string Help, Action<CommandLine, string[]> Run);

/// <summary>The commands that the page's command line has itself. Each throws an <see cref="IOException"/> for the user.</summary>
static class FileCommands
{
	public static readonly SortedDictionary<string, FileCommand> All = new(StringComparer.Ordinal) {
		["cat"] = new("prints files", (shell, arguments) => {
			foreach (string file in arguments)
				shell.Print(File.ReadAllText(shell.FullPath(file)));
		}),
		["cd"] = new("changes the folder", ChangeFolder),
		["clear"] = new("clears the screen", (shell, _) => {
			shell.Terminal.PrintRaw("\x1b[H\x1b[2J\x1b[3J");
			shell.Terminal.CursorLine = "";
		}),
		["cp"] = new("copies a file (-r: a folder)", (shell, arguments) => Transfer(shell, arguments, moves: false)),
		["echo"] = new("prints its arguments", (shell, arguments) => shell.Print(string.Join(' ', arguments) + "\n")),
		["env"] = new("the environment variables", (shell, _) => {
			foreach (var (name, value) in shell.Terminal.Environment.OrderBy(variable => variable.Key, StringComparer.Ordinal))
				shell.Print($"{name}={value}\n");
		}),
		["export"] = new("NAME=value, for later programs", (shell, arguments) => {
			foreach (string argument in arguments) {
				if (argument.Split('=', 2) is [{ Length: > 0 } name, var value])
					shell.Terminal.Environment[name] = value;
			}
		}),
		["help"] = new("this list", (shell, _) => shell.Print(Help())),
		["ls"] = new("lists files (-a, -l)", List),
		["mkdir"] = new("makes folders", (shell, arguments) => {
			foreach (string folder in arguments.Where(argument => !IsOption(argument)))
				Directory.CreateDirectory(shell.FullPath(folder));
		}),
		["mv"] = new("moves or renames", (shell, arguments) => Transfer(shell, arguments, moves: true)),
		["pwd"] = new("the current folder", (shell, _) => shell.Print(shell.Terminal.Folder + "\n")),
		["rm"] = new("deletes files (-r: folders)", Remove),
		["touch"] = new("makes empty files", (shell, arguments) => {
			foreach (string file in arguments.Select(shell.FullPath)) {
				if (File.Exists(file))
					File.SetLastWriteTime(file, DateTime.Now);
				else
					File.WriteAllText(file, "");
			}
		}),
	};

	static bool IsOption(string argument) => argument.Length > 1 && argument[0] == '-';

	static bool HasOption(string[] arguments, char option) => arguments.Any(argument => IsOption(argument) && argument.Contains(option));

	static string Help()
	{
		string commands = string.Concat(All.Select(command => $"  \x1b[36m{command.Key,-8}\x1b[0m{command.Value.Help}\n"));
		return commands
			+ "  \x1b[36mdotnet\x1b[0m  build, restore, clean, msbuild, run, --version, or a built program (dotnet bin/.../App.dll)\n"
			+ "  \x1b[36mexit\x1b[0m    ends this terminal\n"
			+ "Also: && || ; > >> * ? $NAME \"...\" '...', Tab, the arrow keys, Ctrl+C, Ctrl+D, Ctrl+L. A program file runs by its path.\n";
	}

	static void ChangeFolder(CommandLine shell, string[] arguments)
	{
		const string previous = "OLDPWD";
		Terminal terminal = shell.Terminal;
		string target = arguments switch {
			[] => CommandLine.Home,
			["-", ..] => terminal.Environment.GetValueOrDefault(previous, terminal.Folder),
			[var folder, ..] => shell.FullPath(folder),
		};
		if (!Directory.Exists(target))
			throw new IOException($"no such folder: {arguments.FirstOrDefault()}");
		terminal.Environment[previous] = terminal.Folder;
		terminal.Folder = target.Length > 1 ? target.TrimEnd('/') : target;
	}

	static void Remove(CommandLine shell, string[] arguments)
	{
		foreach (string name in arguments.Where(argument => !IsOption(argument))) {
			string path = shell.FullPath(name).TrimEnd('/');
			if (File.Exists(path))
				File.Delete(path);
			else if (!Directory.Exists(path + "/")) {
				if (!HasOption(arguments, 'f'))
					throw new IOException($"no such file: {name}");
			} else if (!HasOption(arguments, 'r'))
				throw new IOException($"{name} is a folder (rm -r)");
			else if (IsInside(shell.Terminal.Folder, path))
				throw new IOException($"{name} holds the current folder");
			else
				Directory.Delete(path, recursive: true);
		}
	}

	static bool IsInside(string path, string folder) => (path + "/").StartsWith(folder + "/", StringComparison.Ordinal);

	static void Transfer(CommandLine shell, string[] arguments, bool moves)
	{
		string[] names = [.. arguments.Where(argument => !IsOption(argument))];
		if (names.Length < 2)
			throw new ArgumentException("needs a source and a target");
		string target = shell.FullPath(names[^1]);
		bool intoFolder = Directory.Exists(target);
		if (names.Length > 2 && !intoFolder)
			throw new IOException($"{names[^1]} is not a folder");
		foreach (string name in names[..^1]) {
			string from = shell.FullPath(name).TrimEnd('/');
			string to = intoFolder ? Path.Combine(target, Path.GetFileName(from)) : target.TrimEnd('/');
			if (from == to)
				throw new IOException("source and target are the same");
			if (File.Exists(from)) {
				File.Copy(from, to, overwrite: true);
				if (moves)
					File.Delete(from);
				continue;
			}
			if (!Directory.Exists(from))
				throw new IOException($"no such file or folder: {name}");
			if (!moves && !HasOption(arguments, 'r'))
				throw new IOException($"{name} is a folder (cp -r)");
			if (IsInside(to, from))
				throw new IOException("a folder cannot go into itself");
			CopyFolder(from, to);
			if (moves)
				Directory.Delete(from, recursive: true);
		}
	}

	static void CopyFolder(string from, string to)
	{
		Directory.CreateDirectory(to);
		foreach (string folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
			Directory.CreateDirectory(to + folder[from.Length..]);
		foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
			File.Copy(file, to + file[from.Length..], overwrite: true);
	}

	#region ls

	static void List(CommandLine shell, string[] arguments)
	{
		string[] names = [.. arguments.Where(argument => !IsOption(argument)).DefaultIfEmpty(".")];
		foreach (string name in names) {
			if (!File.Exists(shell.FullPath(name)) && !Directory.Exists(shell.FullPath(name)))
				throw new IOException($"no such file or folder: {name}");
		}
		bool isLong = HasOption(arguments, 'l');
		(string, FileSystemInfo)[] files = [.. names.Where(name => File.Exists(shell.FullPath(name))).Select(name => (name, (FileSystemInfo)new FileInfo(shell.FullPath(name))))];
		Print(shell, files, isLong);
		foreach (string folder in names.Where(name => Directory.Exists(shell.FullPath(name)))) {
			if (names.Length > 1)
				shell.Print(folder + ":\n");
			var content = new DirectoryInfo(shell.FullPath(folder)).EnumerateFileSystemInfos()
				.Where(file => file.Name[0] != '.' || HasOption(arguments, 'a'))
				.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
				.Select(file => (file.Name, file));
			Print(shell, [.. content], isLong);
		}
	}

	static void Print(CommandLine shell, (string Name, FileSystemInfo File)[] files, bool isLong)
	{
		bool isScreen = shell.Terminal.Redirection == null;
		string Shown(string name, FileSystemInfo file) => isScreen && file is DirectoryInfo ? $"\x1b[34m{name}\x1b[0m/" : name;
		if (isLong) {
			foreach (var (name, file) in files) {
				string size = file is FileInfo { Length: var length } ? length.ToString("N0", CultureInfo.InvariantCulture) : "";
				shell.Print($"{size,14}  {file.LastWriteTime:yyyy-MM-dd HH:mm}  {Shown(name, file)}\n");
			}
		} else if (!isScreen) {
			foreach (var (name, _) in files)
				shell.Print(name + "\n");
		} else if (files.Length > 0) {
			// In columns, read from top to bottom.
			int[] widths = [.. files.Select(file => LineEditor.Width(Shown(file.Name, file.File)))];
			int columnWidth = widths.Max() + 2;
			int columns = Math.Max(1, shell.Terminal.Columns / columnWidth);
			int rows = (files.Length + columns - 1) / columns;
			for (int row = 0; row < rows; row++) {
				for (int i = row; i < files.Length; i += rows) {
					shell.Print(Shown(files[i].Name, files[i].File));
					if (i + rows < files.Length)
						shell.Print(new string(' ', columnWidth - widths[i]));
				}
				shell.Print("\n");
			}
		}
	}

	#endregion
}
