using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Commands;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// C# file-based apps (<c>dotnet run app.cs</c>, .NET 10 and later): a single .cs file whose directives (<c>#!</c>,
	/// <c>#:package</c>, <c>#:sdk</c>, <c>#:property</c> and the rest) stand in for a project. See doc/technotes/file-based-apps.md.
	/// </summary>
	public static class FileBasedApps
	{
		/// <summary>How many leading lines are read looking for a directive: they must all come before the code.</summary>
		const int MaxLeadingLines = 200;

		/// <summary>
		/// Whether <paramref name="fileName"/> is a file-based app: a .cs file starting with a <c>#!</c> line or with <c>#:</c>
		/// directives, which only blank lines and <c>//</c> comments may precede; or a plain .cs file that is a program
		/// (top-level statements or a static Main) with no C# project in its folder or above. The C# service draws the same line.
		/// </summary>
		public static bool IsEntryPoint(string fileName)
		{
			if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || !File.Exists(fileName))
				return false;
			try {
				using (var reader = new StreamReader(fileName, detectEncodingFromByteOrderMarks: true)) {
					if (StartsWithDirectives(ReadLines(reader)))
						return true;
				}
				// Most files belong to a project: looking for it is much cheaper than parsing a file of thousands of lines.
				return !CSharpVBLanguageService.IsBelowCSharpProject(Path.GetFullPath(fileName)) && HasEntryPoint(fileName);
			} catch (IOException) {
				return false;
			} catch (UnauthorizedAccessException) {
				return false;
			}
		}

		/// <summary>Menus ask again and again, so a file is parsed once for each time it was written.</summary>
		static readonly ConcurrentDictionary<string, (DateTime Written, long Length, bool HasEntryPoint)> parsedFiles = new();

		static bool HasEntryPoint(string fileName)
		{
			var info = new FileInfo(fileName);
			var (written, length) = (info.LastWriteTimeUtc, info.Length);
			if (parsedFiles.TryGetValue(info.FullName, out var parsed) && parsed.Written == written && parsed.Length == length)
				return parsed.HasEntryPoint;
			bool hasEntryPoint = CSharpVBLanguageService.HasEntryPoint(File.ReadAllText(fileName));
			parsedFiles[info.FullName] = (written, length, hasEntryPoint);
			return hasEntryPoint;
		}

		static IEnumerable<string> ReadLines(TextReader reader)
		{
			for (int i = 0; i < MaxLeadingLines && reader.ReadLine() is { } line; i++)
				yield return line;
		}

		/// <inheritdoc cref="IsEntryPoint"/>
		public static bool StartsWithDirectives(IEnumerable<string> lines)
		{
			bool first = true;
			foreach (string raw in lines) {
				string line = raw.Trim();
				if (first && line.StartsWith("#!", StringComparison.Ordinal))
					return true;
				first = false;
				if (line.StartsWith("#:", StringComparison.Ordinal))
					return true;
				if (line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
					return false;
			}
			return false;
		}

		/// <summary>
		/// The file-based apps at the top of <paramref name="directory"/>, in name order. None when the folder holds a project
		/// or a solution: <c>dotnet run app.cs</c> runs that project there, so the folder is opened as a solution instead.
		/// </summary>
		public static IReadOnlyList<string> FindEntryPoints(string directory)
		{
			if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || HasProjectOrSolution(directory))
				return Array.Empty<string>();
			try {
				return Directory.EnumerateFiles(directory, "*.cs", SearchOption.TopDirectoryOnly)
					.Where(IsEntryPoint)
					.OrderBy(path => path, StringComparer.Ordinal)
					.ToList();
			} catch (IOException) {
				return Array.Empty<string>();
			} catch (UnauthorizedAccessException) {
				return Array.Empty<string>();
			}
		}

		/// <summary>Whether <paramref name="directory"/> holds an MSBuild project or a solution of its own.</summary>
		public static bool HasProjectOrSolution(string directory)
		{
			try {
				return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly).Any(path => {
					string extension = Path.GetExtension(path);
					return extension.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
						|| extension.Equals(".sln", StringComparison.OrdinalIgnoreCase)
						|| extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase);
				});
			} catch (IOException) {
				return false;
			} catch (UnauthorizedAccessException) {
				return false;
			}
		}
	}

	/// <summary>The program <c>dotnet run-api</c> says a built file-based app runs as.</summary>
	public sealed record FileBasedAppRunCommand(string ExecutablePath, string Arguments, string WorkingDirectory, IReadOnlyDictionary<string, string> Environment);

	/// <summary>
	/// A profile of a file-based app's launch settings that the SDK can run: <c>"commandName": "Project"</c> runs the app,
	/// <c>"Executable"</c> runs <see cref="ExecutablePath"/> instead (both spelled exactly so, as the SDK requires).
	/// </summary>
	public sealed record FileBasedAppLaunchProfile(string Name, bool IsExecutable, string ExecutablePath, string CommandLineArgs,
		string WorkingDirectory, IReadOnlyDictionary<string, string> Environment);

	/// <summary>
	/// Runs and debugs a C# file-based app with the SDK selected in Tools &gt; Options &gt; .NET SDK (never another one found on
	/// the machine). Run is <c>dotnet run --file</c> in the integrated terminal; Debug builds with <c>dotnet build</c>, asks
	/// <c>dotnet run-api</c> for the program the build produced and starts that under the debugger. Both run workspace code
	/// (<c>#:package</c> restores, <c>#:sdk</c> imports MSBuild logic), so both demand <see cref="TrustCapability.RunProgram"/>.
	/// </summary>
	public static class FileBasedAppRunner
	{
		/// <summary>The arguments of <c>dotnet</c> that run <paramref name="file"/>, even in a folder that also holds a project.</summary>
		public static IReadOnlyList<string> RunArguments(string file, string launchProfile = null)
			=> launchProfile == null ? new[] { "run", "--file", file } : new[] { "run", "--file", file, "--launch-profile", launchProfile };

		/// <summary>The terminal of a run: running an app that still runs shows its tab instead of starting it twice.</summary>
		public static string SessionKey(string file) => "dotnet:run:" + file;

		/// <summary>The request <c>dotnet run-api</c> reads on standard input for the program of <paramref name="file"/>.</summary>
		public static string RunCommandRequest(string file)
			=> JsonSerializer.Serialize(new Dictionary<string, string> { ["$type"] = "GetRunCommand", ["EntryPointFileFullPath"] = file });

		/// <summary>
		/// Reads <c>dotnet run-api</c>'s answer to <see cref="RunCommandRequest"/>. Throws <see cref="InvalidOperationException"/>
		/// with the SDK's own message when it answered with an error or not with a program.
		/// </summary>
		public static FileBasedAppRunCommand ParseRunCommand(string json, string file)
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			string type = root.TryGetProperty("$type", out var typeElement) ? typeElement.GetString() : null;
			if (type != "RunCommand") {
				string message = root.TryGetProperty("Message", out var messageElement) ? messageElement.GetString() : null;
				throw new InvalidOperationException("dotnet run-api did not describe how to run " + Path.GetFileName(file)
					+ (string.IsNullOrEmpty(message) ? "." : ": " + message));
			}
			string String(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
			var environment = new Dictionary<string, string>();
			if (root.TryGetProperty("EnvironmentVariables", out var variables) && variables.ValueKind == JsonValueKind.Object)
				foreach (var variable in variables.EnumerateObject())
					environment[variable.Name] = variable.Value.GetString();
			string executable = String("ExecutablePath");
			if (string.IsNullOrEmpty(executable))
				throw new InvalidOperationException("dotnet run-api named no program for " + Path.GetFileName(file) + ".");
			string workingDirectory = String("WorkingDirectory");
			return new FileBasedAppRunCommand(executable, String("CommandLineArguments") ?? "",
				string.IsNullOrEmpty(workingDirectory) ? Path.GetDirectoryName(file) : workingDirectory, environment);
		}

		/// <summary>Ctrl+F5: runs <paramref name="file"/> in the integrated terminal. Tells the user why when it cannot.</summary>
		public static bool TryRun(string file)
		{
			SD.MainThread.VerifyAccess();
			if (!Prepare(out var sdk))
				return false;
			if (SD.Services.GetService(typeof(ITerminalHost)) is not ITerminalHost terminal) {
				SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.TerminalUnavailable}", Path.GetFileName(file)));
				return false;
			}
			var request = new TerminalLaunchRequest {
				Executable = sdk.DotnetExecutablePath,
				Arguments = RunArguments(file, StoredLaunchProfile(file) is string stored && ReadLaunchProfiles(file).Any(p => p.Name == stored) ? stored : null),
				WorkingDirectory = Path.GetDirectoryName(file),
				Title = Path.GetFileName(file),
				SessionKey = SessionKey(file),
				Environment = DotNetSdkService.GetEnvironmentVariablesFor(sdk),
			};
			// The run builds the file again, so the errors of its last build are out of date
			if (Building == null)
				TaskService.ClearExceptCommentTasks();
			terminal.OpenTerminalAsync(request).FireAndForget();
			Extensibility.WalkthroughService.OnActionDone(typeof(Commands.RunFileBasedApp));
			return true;
		}

		/// <summary>
		/// The launch settings of <paramref name="file"/>: <c>&lt;name&gt;.run.json</c> beside it, a <c>launchSettings.json</c>
		/// whose first <c>Project</c> profile gives the app's command line arguments and environment variables. The SDK reads it
		/// for both <c>dotnet run --file</c> (Ctrl+F5) and <c>dotnet run-api</c> (F5), so the IDE keeps no arguments of its own.
		/// </summary>
		public static string LaunchSettingsFile(string file) => Path.ChangeExtension(file, ".run.json");

		/// <summary>What <see cref="TryEditLaunchSettings"/> writes when <paramref name="file"/> has no launch settings yet.</summary>
		public static string LaunchSettingsTemplate(string file)
		{
			string name = JsonSerializer.Serialize(Path.GetFileNameWithoutExtension(file));
			return "{\n"
				+ "  \"$schema\": \"https://json.schemastore.org/launchsettings.json\",\n"
				+ "  \"profiles\": {\n"
				+ "    " + name + ": {\n"
				+ "      \"commandName\": \"Project\",\n"
				+ "      \"commandLineArgs\": \"\",\n"
				+ "      \"environmentVariables\": {}\n"
				+ "    }\n"
				+ "  }\n"
				+ "}\n";
		}

		/// <summary>
		/// Debug menu: opens the launch settings of <paramref name="file"/> in the editor, first writing
		/// <see cref="LaunchSettingsTemplate"/> when there are none. Opening runs nothing, so it needs no trust.
		/// </summary>
		public static bool TryEditLaunchSettings(string file)
		{
			SD.MainThread.VerifyAccess();
			string settings = LaunchSettingsFile(file);
			try {
				if (!File.Exists(settings))
					using (var stream = new FileStream(settings, FileMode.CreateNew, FileAccess.Write))
					using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
						writer.Write(LaunchSettingsTemplate(file));
			} catch (IOException) when (File.Exists(settings)) {
				// Written meanwhile by someone else: open theirs.
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				SD.MessageService.ShowError(StringParser.Format("${res:Devices.CreateFailed}", Path.GetFileName(settings), ex.Message));
				return false;
			}
			return SD.FileService.OpenFile(FileName.Create(settings)) != null;
		}

		/// <summary>The profiles of <paramref name="file"/>'s launch settings in file order; empty when it has none or they do not parse.</summary>
		public static IReadOnlyList<FileBasedAppLaunchProfile> ReadLaunchProfiles(string file)
		{
			string settings = LaunchSettingsFile(file);
			try {
				return File.Exists(settings) ? ParseLaunchProfiles(File.ReadAllText(settings)) : Array.Empty<FileBasedAppLaunchProfile>();
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) {
				return Array.Empty<FileBasedAppLaunchProfile>();
			}
		}

		/// <summary>
		/// The runnable profiles of launch settings <paramref name="json"/>, in file order. Like the SDK it accepts comments
		/// and trailing commas and skips profiles of any other command name, such as IIS Express or Docker ones.
		/// </summary>
		public static IReadOnlyList<FileBasedAppLaunchProfile> ParseLaunchProfiles(string json)
		{
			using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
			var result = new List<FileBasedAppLaunchProfile>();
			if (document.RootElement.ValueKind != JsonValueKind.Object
				|| !document.RootElement.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Object)
				return result;
			foreach (var profile in profiles.EnumerateObject()) {
				if (profile.Value.ValueKind != JsonValueKind.Object)
					continue;
				string String(string name) => profile.Value.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
				string command = String("commandName");
				if (command != "Project" && command != "Executable")
					continue;
				var environment = new Dictionary<string, string>(StringComparer.Ordinal);
				if (profile.Value.TryGetProperty("environmentVariables", out var variables) && variables.ValueKind == JsonValueKind.Object)
					foreach (var variable in variables.EnumerateObject())
						if (variable.Value.ValueKind == JsonValueKind.String)
							environment[variable.Name] = variable.Value.GetString();
				result.Add(new FileBasedAppLaunchProfile(profile.Name, command == "Executable", String("executablePath"),
					String("commandLineArgs") ?? "", String("workingDirectory"), environment));
			}
			return result;
		}

		const string LaunchProfilesProperty = "FileBasedApps.LaunchProfiles";

		static Properties StoredLaunchProfiles => SD.PropertyService.NestedProperties(LaunchProfilesProperty);

		/// <summary>The profile name the user chose for <paramref name="file"/> in Debug &gt; File-Based App Launch Profile, or null.</summary>
		public static string StoredLaunchProfile(string file)
		{
			string name = StoredLaunchProfiles.Get(Path.GetFullPath(file), string.Empty);
			return name.Length == 0 ? null : name;
		}

		/// <summary>Makes <paramref name="name"/> the profile F5 and Ctrl+F5 run <paramref name="file"/> with; null forgets the choice.</summary>
		public static void SelectLaunchProfile(string file, string name)
		{
			if (string.IsNullOrEmpty(name))
				StoredLaunchProfiles.Remove(Path.GetFullPath(file));
			else
				StoredLaunchProfiles.Set(Path.GetFullPath(file), name);
		}

		/// <summary>
		/// The profile a run uses: the stored choice while <paramref name="profiles"/> still has it, else the first one, as the
		/// SDK takes when given none; null when there are no profiles.
		/// </summary>
		public static FileBasedAppLaunchProfile EffectiveLaunchProfile(IReadOnlyList<FileBasedAppLaunchProfile> profiles, string stored)
			=> profiles.FirstOrDefault(p => p.Name == stored) ?? profiles.FirstOrDefault();

		/// <summary>
		/// The program F5 debugs for <paramref name="selected"/> when <c>dotnet run-api</c>, which always takes the first
		/// profile, described <paramref name="command"/> with another one (named by its <c>DOTNET_LAUNCH_PROFILE</c>). Follows
		/// the SDK: a <c>Project</c> profile runs <paramref name="appProgram"/> from the app's working directory with the profile's
		/// arguments; an <c>Executable</c> profile runs its own program, from its working directory (relative to the app's
		/// folder) when it names one. The variables the replaced profile set are dropped and the selected profile's added.
		/// Returns <paramref name="command"/> unchanged when it already came from <paramref name="selected"/>.
		/// </summary>
		public static FileBasedAppRunCommand ApplyLaunchProfile(FileBasedAppRunCommand command, string file,
			IReadOnlyList<FileBasedAppLaunchProfile> profiles, FileBasedAppLaunchProfile selected, string appProgram)
		{
			command.Environment.TryGetValue(LaunchProfileVariable, out string used);
			if (selected == null || used == selected.Name)
				return command;
			var environment = new Dictionary<string, string>(command.Environment, StringComparer.Ordinal);
			var replaced = profiles.FirstOrDefault(p => p.Name == used);
			if (replaced != null)
				foreach (var variable in replaced.Environment)
					environment.Remove(variable.Key);
			foreach (var variable in selected.Environment)
				environment[variable.Key] = variable.Value;
			environment[LaunchProfileVariable] = selected.Name;
			string directory = Path.GetDirectoryName(file);
			if (!selected.IsExecutable)
				return new FileBasedAppRunCommand(appProgram, selected.CommandLineArgs, directory, environment);
			if (string.IsNullOrEmpty(selected.ExecutablePath))
				throw new InvalidOperationException("The launch profile " + selected.Name + " names no executablePath.");
			string workingDirectory = string.IsNullOrEmpty(selected.WorkingDirectory) ? directory : Path.GetFullPath(Path.Combine(directory, selected.WorkingDirectory));
			return new FileBasedAppRunCommand(selected.ExecutablePath, selected.CommandLineArgs, workingDirectory, environment);
		}

		/// <summary>The variable the SDK sets to the name of the profile a program was started with.</summary>
		public const string LaunchProfileVariable = "DOTNET_LAUNCH_PROFILE";

		/// <summary>The arguments of <c>dotnet build</c> that print the program a built <paramref name="file"/> runs as.</summary>
		public static IReadOnlyList<string> AppProgramArguments(string file) => new[] { "build", file, "-getProperty:RunCommand" };

		/// <summary>The folder <c>dotnet project convert</c> makes the project of <paramref name="file"/> in: beside it, named after it.</summary>
		public static string ConvertedProjectDirectory(string file)
			=> Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file));

		/// <summary>The project file <c>dotnet project convert</c> writes for <paramref name="file"/>.</summary>
		public static string ConvertedProjectFile(string file)
			=> Path.Combine(ConvertedProjectDirectory(file), Path.GetFileNameWithoutExtension(file) + ".csproj");

		/// <summary>The project's own copy of <paramref name="file"/>: that is the one it compiles.</summary>
		public static string ConvertedAppFile(string file)
			=> Path.Combine(ConvertedProjectDirectory(file), Path.GetFileName(file));

		/// <summary>The arguments of <c>dotnet</c> that turn <paramref name="file"/> into a project, keeping the file.</summary>
		public static IReadOnlyList<string> ConvertArguments(string file) => new[] { "project", "convert", file };

		/// <summary>
		/// Gives the converted project of <paramref name="file"/> the app's launch settings, which <c>dotnet project convert</c>
		/// leaves behind: <c>&lt;name&gt;.run.json</c> becomes the project's <c>Properties/launchSettings.json</c>, whose profile
		/// already has the project's name. False when the app has none or the project has its own.
		/// </summary>
		public static bool CopyLaunchSettings(string file)
		{
			string source = LaunchSettingsFile(file);
			string target = Path.Combine(ConvertedProjectDirectory(file), "Properties", "launchSettings.json");
			if (!File.Exists(source) || File.Exists(target))
				return false;
			Directory.CreateDirectory(Path.GetDirectoryName(target));
			File.Copy(source, target);
			return true;
		}

		/// <summary>
		/// Build menu: <c>dotnet project convert</c> on <paramref name="file"/> into the Build output, with the SDK and trust
		/// rules of a build; the app file stays. Then offers to open the project. Tells the user why when it cannot.
		/// </summary>
		public static bool TryConvertToProject(string file)
		{
			SD.MainThread.VerifyAccess();
			string directory = ConvertedProjectDirectory(file);
			if (Directory.Exists(directory) || File.Exists(directory)) {
				SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.ConvertTargetExists}", Path.GetFileName(file), directory));
				return false;
			}
			if (!Prepare(out var sdk))
				return false;
			TaskService.BuildMessageViewCategory.ClearText();
			ConvertAsync(file, sdk).FireAndForget();
			return true;
		}

		static async Task ConvertAsync(string file, DotNetSdkInfo sdk)
		{
			string name = Path.GetFileName(file);
			try {
				using var convert = new ProcessRunner { WorkingDirectory = Path.GetDirectoryName(file) };
				foreach (var variable in DotNetSdkService.GetEnvironmentVariablesFor(sdk))
					convert.EnvironmentVariables[variable.Key] = variable.Value;
				int exitCode = await convert.RunInOutputPadAsync(TaskService.BuildMessageViewCategory, sdk.DotnetExecutablePath, ConvertArguments(file).ToArray()).ConfigureAwait(false);
				string project = ConvertedProjectFile(file);
				if (exitCode != 0 || !File.Exists(project)) {
					await SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.ConvertFailed}", name))).ConfigureAwait(false);
					return;
				}
				CopyLaunchSettings(file);
				await SD.MainThread.InvokeAsync(() => {
					if (SD.MessageService.AskQuestion(StringParser.Format("${res:FileBasedApp.Converted}", name, project), "${res:XML.MainMenu.BuildMenu.ConvertFileBasedApp}")
					    && SD.ProjectService.OpenSolutionOrProject(FileName.Create(project)) && File.Exists(ConvertedAppFile(file)))
						SD.FileService.OpenFile(FileName.Create(ConvertedAppFile(file)));
				}).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not convert " + file + " to a project.", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.ConvertError}", name, ex.Message))).FireAndForget();
			}
		}

		/// <summary>The arguments of <c>dotnet build</c> for <paramref name="file"/>; a rebuild ignores what an earlier build left.</summary>
		public static IReadOnlyList<string> BuildArguments(string file, bool rebuild)
			=> rebuild ? new[] { "build", file, "--no-incremental" } : new[] { "build", file };

		/// <summary>The app being built by <see cref="TryBuild"/> or <see cref="TryDebug"/>, or null; one build at a time.</summary>
		public static string Building { get; private set; }

		/// <summary>
		/// Build menu: builds (or rebuilds) <paramref name="file"/> with <c>dotnet build</c> into the Build output, which also
		/// gives the editor the build's references (doc/technotes/file-based-apps.md). Tells the user why when it cannot.
		/// </summary>
		public static bool TryBuild(string file, bool rebuild)
		{
			SD.MainThread.VerifyAccess();
			if (!Prepare(out var sdk) || !Claim(file))
				return false;
			TaskService.BuildMessageViewCategory.ClearText();
			BuildReportingAsync(file, sdk, rebuild).FireAndForget();
			return true;
		}

		/// <summary>
		/// Makes <paramref name="file"/> the app being built, on the main thread, before anything else happens: a second
		/// build while one runs is refused here, so it neither clears the running build's output nor reports a failure.
		/// </summary>
		static bool Claim(string file)
		{
			if (Building != null) {
				SD.MessageService.ShowWarning(StringParser.Format("${res:FileBasedApp.StillBuilding}", Path.GetFileName(Building)));
				return false;
			}
			Building = file;
			TaskService.ClearExceptCommentTasks();
			return true;
		}

		static async Task BuildReportingAsync(string file, DotNetSdkInfo sdk, bool rebuild)
		{
			try {
				if (!await BuildAsync(file, sdk, rebuild).ConfigureAwait(false))
					await ReportFailureAsync(file).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not build " + file + ".", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.BuildError}", Path.GetFileName(file), ex.Message))).FireAndForget();
			}
		}

		/// <summary>
		/// Runs <c>dotnet build</c> on <paramref name="file"/> with the selected SDK, which <see cref="Claim"/> made the app being
		/// built; false when it failed. Releases the claim when done.
		/// </summary>
		static async Task<bool> BuildAsync(string file, DotNetSdkInfo sdk, bool rebuild)
		{
			try {
				string directory = Path.GetDirectoryName(file);
				using var build = new ProcessRunner { WorkingDirectory = directory };
				foreach (var variable in DotNetSdkService.GetEnvironmentVariablesFor(sdk))
					build.EnvironmentVariables[variable.Key] = variable.Value;
				var output = new CapturingOutputCategory(TaskService.BuildMessageViewCategory);
				bool succeeded = await build.RunInOutputPadAsync(output, sdk.DotnetExecutablePath, BuildArguments(file, rebuild).ToArray()).ConfigureAwait(false) == 0;
				var errors = ParseBuildOutput(output.Text, directory);
				await SD.MainThread.InvokeAsync(() => {
					foreach (var error in errors)
						TaskService.Add(new SDTask(error));
					if (errors.Any(error => !error.IsWarning))
						SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Gui.ErrorListPad")?.BringPadToFront();
				}).ConfigureAwait(false);
				return succeeded;
			} finally {
				await SD.MainThread.InvokeAsync(() => { Building = null; }).ConfigureAwait(false);
			}
		}

		/// <summary>Tells the user a build failed, unless the Error List already lists why.</summary>
		static Task ReportFailureAsync(string file) => SD.MainThread.InvokeAsync(() => {
			if (!TaskService.Tasks.Any(task => task.TaskType == TaskType.Error))
				SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.BuildFailed}", Path.GetFileName(file)));
		});

		/// <summary>
		/// MSBuild's canonical messages: <c>origin(line,column): error CODE: text [project]</c>, where the position, the code and
		/// the project are optional and the origin may be a tool name instead of a file.
		/// </summary>
		static readonly Regex CanonicalMessage = new(
			@"^\s*(?<origin>.+?)(?:\((?<line>\d+)(?:,(?<column>\d+))?(?:,\d+,\d+)?\))?\s*:\s*(?<category>error|warning)(?:\s+(?<code>[A-Za-z]+\d+))?\s*:\s*(?<text>.*?)(?:\s+\[[^\]]+\])?\s*$",
			RegexOptions.CultureInvariant);

		/// <summary>
		/// The errors and warnings in <c>dotnet build</c>'s console <paramref name="output"/>, each once (MSBuild may repeat them in a
		/// summary), for the Error List. A relative origin is taken from <paramref name="directory"/>; an origin that is not a file
		/// path (a tool name such as <c>CSC</c>) gives no location.
		/// </summary>
		public static IReadOnlyList<BuildError> ParseBuildOutput(string output, string directory)
		{
			var errors = new List<BuildError>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var line in (output ?? string.Empty).Split('\n')) {
				var match = CanonicalMessage.Match(line.TrimEnd('\r'));
				if (!match.Success || !seen.Add(match.Value.Trim()))
					continue;
				string origin = match.Groups["origin"].Value.Trim();
				bool isFile = match.Groups["line"].Success || origin.IndexOfAny(new[] { '/', '\\' }) >= 0 || Path.HasExtension(origin);
				string fileName = isFile ? (Path.IsPathRooted(origin) || directory == null ? origin : Path.GetFullPath(Path.Combine(directory, origin))) : string.Empty;
				errors.Add(new BuildError(fileName,
					match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value) : -1,
					match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value) : -1,
					match.Groups["code"].Value, match.Groups["text"].Value) {
					IsWarning = match.Groups["category"].Value == "warning",
				});
			}
			return errors;
		}

		/// <summary>Writes to the Build output and keeps a copy of the text, which <see cref="ParseBuildOutput"/> reads.</summary>
		sealed class CapturingOutputCategory : IOutputCategory
		{
			readonly IOutputCategory inner;
			readonly StringBuilder text = new();

			public CapturingOutputCategory(IOutputCategory inner) => this.inner = inner;

			public string Text { get { lock (text) return text.ToString(); } }
			public string DisplayName => inner.DisplayName;
			public void Activate(bool bringPadToFront = false) => inner.Activate(bringPadToFront);
			public void Clear() => inner.Clear();

			public void AppendText(RichText richText)
			{
				lock (text) text.Append(richText.Text);
				inner.AppendText(richText);
			}

			public void AppendLine(RichText richText)
			{
				lock (text) text.Append(richText.Text).Append('\n');
				inner.AppendLine(richText);
			}
		}

		/// <summary>F5: builds <paramref name="file"/>, then debugs the program the build produced. Tells the user why when it cannot.</summary>
		public static bool TryDebug(string file)
		{
			SD.MainThread.VerifyAccess();
			if (!Prepare(out var sdk) || !Claim(file))
				return false;
			DebugAsync(file, sdk).FireAndForget();
			Extensibility.WalkthroughService.OnActionDone(typeof(Commands.RunFileBasedApp)); // F5 runs the file too
			return true;
		}

		static bool Prepare(out DotNetSdkInfo sdk)
		{
			sdk = null;
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return false;
			}
			sdk = DotNetSdkService.ResolveEffectiveSdk();
			if (sdk == null) {
				SD.MessageService.ShowError("${res:FileBasedApp.NoSdk}");
				return false;
			}
			SaveAllFiles.SaveAll();
			return true;
		}

		static async Task DebugAsync(string file, DotNetSdkInfo sdk)
		{
			string name = Path.GetFileName(file);
			try {
				// First, so that it always releases the build claim TryDebug made.
				if (!await BuildAsync(file, sdk, rebuild: false).ConfigureAwait(false)) {
					await ReportFailureAsync(file).ConfigureAwait(false);
					return;
				}
				var environment = DotNetSdkService.GetEnvironmentVariablesFor(sdk);
				var command = ParseRunCommand(await AskRunApiAsync(sdk, environment, file).ConfigureAwait(false), file);
				command = await ApplyStoredLaunchProfileAsync(command, file, sdk, environment).ConfigureAwait(false);
				var start = new ProcessStartInfo(command.ExecutablePath, command.Arguments) { WorkingDirectory = command.WorkingDirectory };
				foreach (var variable in environment)
					start.Environment[variable.Key] = variable.Value;
				foreach (var variable in command.Environment)
					start.Environment[variable.Key] = variable.Value;
				await SD.MainThread.InvokeAsync(() => SD.Debugger.Start(start)).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not debug " + file + ".", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.DebugError}", name, ex.Message))).FireAndForget();
			}
		}

		/// <summary>F5 with a profile chosen in Debug &gt; File-Based App Launch Profile: see <see cref="ApplyLaunchProfile"/>.</summary>
		static async Task<FileBasedAppRunCommand> ApplyStoredLaunchProfileAsync(FileBasedAppRunCommand command, string file,
			DotNetSdkInfo sdk, IReadOnlyDictionary<string, string> environment)
		{
			string stored = StoredLaunchProfile(file);
			var profiles = ReadLaunchProfiles(file);
			var selected = profiles.FirstOrDefault(p => p.Name == stored);
			command.Environment.TryGetValue(LaunchProfileVariable, out string used);
			if (selected == null || used == selected.Name)
				return command;
			// run-api's program is the app itself only when the profile it took was a Project one.
			string appProgram = command.ExecutablePath;
			if (!selected.IsExecutable && profiles.FirstOrDefault(p => p.Name == used)?.IsExecutable == true)
				appProgram = await AskAppProgramAsync(sdk, environment, file).ConfigureAwait(false);
			return ApplyLaunchProfile(command, file, profiles, selected, appProgram);
		}

		/// <summary>The program a built <paramref name="file"/> runs as, by <see cref="AppProgramArguments"/>, which builds nothing.</summary>
		static async Task<string> AskAppProgramAsync(DotNetSdkInfo sdk, IReadOnlyDictionary<string, string> environment, string file)
		{
			var info = new ProcessStartInfo(sdk.DotnetExecutablePath) {
				WorkingDirectory = Path.GetDirectoryName(file),
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			foreach (string argument in AppProgramArguments(file))
				info.ArgumentList.Add(argument);
			foreach (var variable in environment)
				info.Environment[variable.Key] = variable.Value;
			using var process = Process.Start(info) ?? throw new InvalidOperationException("dotnet build did not start.");
			var output = process.StandardOutput.ReadToEndAsync();
			var error = process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync().ConfigureAwait(false);
			string answer = (await output.ConfigureAwait(false)).Trim();
			await error.ConfigureAwait(false);
			if (process.ExitCode != 0 || answer.Length == 0)
				throw new InvalidOperationException("dotnet build named no program for " + Path.GetFileName(file) + ": " + answer);
			return answer;
		}

		static async Task<string> AskRunApiAsync(DotNetSdkInfo sdk, IReadOnlyDictionary<string, string> environment, string file)
		{
			var info = new ProcessStartInfo(sdk.DotnetExecutablePath, "run-api") {
				WorkingDirectory = Path.GetDirectoryName(file),
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			foreach (var variable in environment)
				info.Environment[variable.Key] = variable.Value;
			using var process = Process.Start(info) ?? throw new InvalidOperationException("dotnet run-api did not start.");
			await process.StandardInput.WriteLineAsync(RunCommandRequest(file)).ConfigureAwait(false);
			process.StandardInput.Close();
			var output = process.StandardOutput.ReadToEndAsync();
			var error = process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync().ConfigureAwait(false);
			string answer = (await output.ConfigureAwait(false)).Trim();
			if (answer.Length == 0)
				throw new InvalidOperationException("dotnet run-api gave no answer (exit code " + process.ExitCode + "): " + (await error.ConfigureAwait(false)).Trim());
			return answer;
		}
	}
}
