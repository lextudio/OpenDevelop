using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What the page has in place of a shell: a few commands for files, `dotnet` and, where there is one, `git`.</summary>
sealed partial class CommandLine(Terminal terminal)
{
	static readonly List<string> history = [];
	int lastCode;

	/// <summary>The lines entered in all terminals.</summary>
	public IReadOnlyList<string> History => history;

	public Terminal Terminal => terminal;

	public string FullPath(string path) => Path.GetFullPath(path == "" ? "." : path, terminal.Folder);

	[GeneratedRegex(@"^\s*exit(\s+(?<code>\d+))?\s*$")]
	private static partial Regex ExitCommand();

	/// <returns>The exit code of the terminal.</returns>
	public async Task<int> RunInteractively()
	{
		terminal.Print("A small command line: \x1b[36mhelp\x1b[0m lists what it knows.\n");
		while (!terminal.Exit.IsCompleted) {
			string folder = terminal.Folder;
			string shown = folder == Dotnet.Home || folder.StartsWith(Dotnet.Home + "/") ? "~" + folder[Dotnet.Home.Length..] : folder;
			string title = Path.GetFileName(shown) is { Length: > 0 } name ? name : shown;
			terminal.PrintRaw($"\x1b]0;{title}\x07");
			terminal.Print($"\x1b[32m{shown}\x1b[0m $ ");
			string? line = await new LineEditor(terminal, this).ReadLine();
			if (line == null)
				return lastCode;
			if (string.IsNullOrWhiteSpace(line))
				continue;
			if (history.LastOrDefault() != line)
				history.Add(line);
			if (ExitCommand().Match(line) is { Success: true } exit)
				return exit.Groups["code"].Success && int.TryParse(exit.Groups["code"].Value, out int code) ? code : lastCode;
			await Execute(line);
			if (terminal.CursorLine != "")
				terminal.Print("\n"); // The prompt starts on a line of its own.
		}
		return lastCode;
	}

	/// <returns>The exit code of the last command that ran.</returns>
	public async Task<int> Execute(string line)
	{
		try {
			CommandLineParser.Check(line);
		} catch (FormatException e) {
			terminal.PrintError(e.Message);
			return lastCode = 2;
		}
		terminal.IsInterrupted = false;
		string previous = ";";
		foreach (ParsedCommand command in new CommandLineParser(line, Variable, Expand).Parse()) {
			bool runs = previous switch { "&&" => lastCode == 0, "||" => lastCode != 0, _ => true };
			previous = command.Next;
			if (!runs || command.Words.Count == 0)
				continue;
			if (terminal.IsInterrupted)
				break;
			lastCode = await Execute(command);
		}
		return lastCode;
	}

	async Task<int> Execute(ParsedCommand command)
	{
		var (name, arguments) = (command.Words[0], command.Words.Skip(1).ToArray());
		StringBuilder? output = command.OutputFile == null ? null : new();
		terminal.Redirection = output;
		try {
			int code = 0;
			if (FileCommands.All.TryGetValue(name, out FileCommand? builtIn))
				builtIn.Run(this, arguments);
			else
				code = await RunProgram(name, arguments);
			if (output != null) {
				string file = FullPath(command.OutputFile!);
				if (command.Appends)
					File.AppendAllText(file, output.ToString());
				else
					File.WriteAllText(file, output.ToString());
			}
			return code;
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception) {
			terminal.PrintError($"{name}: {e.Message}");
			return 1;
		} finally {
			terminal.Redirection = null;
		}
	}

	/// <summary>Prints what a command has to say, to the screen or to the file after &gt;.</summary>
	public void Print(string text)
	{
		if (terminal.Redirection != null)
			terminal.Redirection.Append(text);
		else
			terminal.Print(text);
	}

	string? Variable(string name) => name switch {
		"?" => lastCode.ToString(),
		"PWD" => terminal.Folder,
		_ => terminal.Environment.GetValueOrDefault(name),
	};

	IReadOnlyList<string> Expand(string pattern)
	{
		string folder = Path.GetDirectoryName(pattern) ?? "/";
		if (!Directory.Exists(FullPath(folder)))
			return [];
		return [.. Directory.GetFileSystemEntries(FullPath(folder), Path.GetFileName(pattern)).Order().Select(file => Path.Combine(folder, Path.GetFileName(file)))];
	}

	/// <summary>What the word can become: with a / after a folder and a space after anything else.</summary>
	public List<string> Complete(string word, bool isCommand)
	{
		if (isCommand && !word.Contains('/'))
			return [.. FileCommands.All.Keys.Concat(Dotnet.HasGit ? ["dotnet", "exit", "git"] : ["dotnet", "exit"]).Where(name => name.StartsWith(word)).Order().Select(name => name + " ")];
		int nameStart = word.LastIndexOf('/') + 1;
		string folder = word[..nameStart], start = word[nameStart..];
		string place = FullPath(folder.StartsWith("~/") ? Dotnet.Home + folder[1..] : folder);
		if (!Directory.Exists(place))
			return [];
		return [.. new DirectoryInfo(place).EnumerateFileSystemInfos()
			.Where(file => file.Name.StartsWith(start) && (start != "" || file.Name[0] != '.'))
			.OrderBy(file => file.Name)
			.Select(file => folder + file.Name + (file is DirectoryInfo ? "/" : " "))];
	}

	#region Programs

	public async Task<int> RunProgram(string program, string[] arguments)
	{
		string name = Path.GetFileName(program);
		if (name is "dotnet" or "dotnet.dll")
			return await RunDotnet(arguments);
		if (name == "git" && Dotnet.HasGit)
			return await terminal.RunGit(arguments);
		if (program.Contains('/')) {
			string file = FullPath(program);
			// A build puts no launcher for the browser beside the program: its name alone means the assembly.
			string assembly = file.EndsWith(".dll") ? file : file + ".dll";
			if (File.Exists(assembly))
				return await terminal.Run([assembly, .. arguments]);
		}
		terminal.PrintError($"{name}: not available {Dotnet.Here}");
		return 127;
	}

	Task<int> RunDotnet(string[] arguments) => arguments switch {
		["run", .. var rest] => RunProject(rest),
		["build" or "restore" or "clean", ..] => terminal.Run([.. ForMSBuild(arguments)]),
		[var file, .. var rest] when file.EndsWith(".dll") => terminal.Run([FullPath(file), .. rest]),
		_ => terminal.Run(arguments),
	};

	/// <summary>Translates the options that the dotnet command translates for MSBuild.</summary>
	IEnumerable<string> ForMSBuild(string[] arguments)
	{
		for (int i = 0; i < arguments.Length; i++) {
			string option = arguments[i];
			string? property = option switch {
				"-c" or "--configuration" => "Configuration",
				"-f" or "--framework" => "TargetFramework",
				"-r" or "--runtime" => "RuntimeIdentifier",
				"-o" or "--output" => "OutputPath",
				_ => null,
			};
			if (property == null && option is not ("-v" or "--verbosity")) {
				yield return option == "--nologo" ? "-nologo" : option;
				continue;
			}
			string value = ++i < arguments.Length ? arguments[i] : throw new ArgumentException($"{option} needs a value");
			if (property == "OutputPath")
				value = FullPath(value).TrimEnd('/') + "/";
			yield return property == null ? "-v:" + value : $"-p:{property}={value}";
		}
	}

	async Task<int> RunProject(string[] arguments)
	{
		int separator = Array.IndexOf(arguments, "--");
		string[] own = separator < 0 ? arguments : arguments[..separator];
		string[] forProgram = separator < 0 ? [] : arguments[(separator + 1)..];
		string? Option(params string[] names) => own.SkipWhile(argument => !names.Contains(argument)).ElementAtOrDefault(1);
		string? framework = Option("-f", "--framework");
		string configuration = Option("-c", "--configuration") ?? "Debug";
		if (own.Any(argument => argument.EndsWith(".cs"))) {
			terminal.PrintError($"dotnet run: a single file cannot run {Dotnet.Here} yet; it needs a project.");
			return 1;
		}

		string project = FullPath(Option("--project", "-p") ?? ".");
		if (Directory.Exists(project))
			project = Directory.GetFiles(project, "*.*proj") is [var single] ? single : throw new IOException($"{project} must have one project file.");
		if (!own.Contains("--no-build")) {
			string[] forFramework = framework == null ? [] : ["-f", framework];
			int buildCode = await RunDotnet(["build", project, "-c", configuration, .. forFramework, "-v", "q", "--nologo"]);
			if (buildCode != 0)
				return buildCode;
		}

		const string programMark = ".runtimeconfig.json";
		string output = Path.Combine(Path.GetDirectoryName(project)!, "bin", configuration);
		FileInfo? newest = !Directory.Exists(output) ? null : new DirectoryInfo(output).GetFiles("*" + programMark, SearchOption.AllDirectories)
			.Where(file => framework == null || file.FullName.Contains($"/{framework}/"))
			.MaxBy(file => file.LastWriteTimeUtc);
		if (newest == null) {
			terminal.PrintError($"dotnet run: {Path.GetFileName(project)} has no program in {output}.");
			return 1;
		}
		return await terminal.Run([newest.FullName[..^programMark.Length] + ".dll", .. forProgram]);
	}

	#endregion
}
