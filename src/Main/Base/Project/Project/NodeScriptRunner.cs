using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>The program and arguments that start a Node script or entry file.</summary>
	public sealed record NodeCommand(string Program, IReadOnlyList<string> Arguments, string WorkingDirectory, string Description);

	/// <summary>A Node program to debug: <c>node &lt;Arguments&gt;</c> in <see cref="WorkingDirectory"/>, with its inspector attached.</summary>
	public sealed record NodeDebugRequest(string Root, string NodeExecutable, IReadOnlyList<string> Arguments, string WorkingDirectory, string Description,
		IReadOnlyDictionary<string, string> Environment = null);

	/// <summary>
	/// The debugger for Node programs. The debugging add-in sets <see cref="Starter"/>; without one F5 only runs the program.
	/// The starter must demand <see cref="TrustCapability.RunProgram"/> itself, like every launch point.
	/// </summary>
	public static class NodeDebug
	{
		public static Func<NodeDebugRequest, Task> Starter { get; set; }
	}

	/// <summary>
	/// Runs the scripts and entry file of a <see cref="NodeProject"/>. Building the command is pure; running it executes
	/// workspace code (an npm script is an arbitrary shell command), so <see cref="RunAsync"/> demands
	/// <see cref="TrustCapability.RunProgram"/> before it starts a process.
	/// </summary>
	public static class NodeScriptRunner
	{
		/// <summary>The script F5 runs when none was chosen, in this order.</summary>
		public static readonly string[] DefaultScriptNames = { "start", "dev" };

		/// <summary>
		/// <c>&lt;package manager&gt; run &lt;script&gt;</c> in the project folder. Null when the package manager's executable
		/// cannot be found.
		/// </summary>
		public static NodeCommand CreateScriptCommand(NodeProject project, string scriptName, Func<string, string> findExecutable = null)
		{
			if (project == null)
				throw new ArgumentNullException(nameof(project));
			if (string.IsNullOrWhiteSpace(scriptName) || project.Scripts.All(s => s.Name != scriptName))
				throw new ArgumentException("The project has no script named '" + scriptName + "'.", nameof(scriptName));
			string manager = project.PackageManager;
			string program = (findExecutable ?? FindPackageManager)(manager);
			if (program == null)
				return null;
			return Wrap(program, new[] { "run", scriptName }, project.Root, manager + " run " + scriptName);
		}

		/// <summary><c>node &lt;file&gt;</c> in the project folder; null when Node cannot be found.</summary>
		public static NodeCommand CreateFileCommand(NodeProject project, string file, string nodeExecutable = null)
		{
			if (project == null)
				throw new ArgumentNullException(nameof(project));
			if (string.IsNullOrWhiteSpace(file))
				throw new ArgumentException("A file is required.", nameof(file));
			string node = nodeExecutable ?? NodeRuntimeLocator.TryFindNode();
			if (node == null)
				return null;
			string full = Path.GetFullPath(file, project.Root);
			return new NodeCommand(node, new[] { full }, project.Root, "node " + Path.GetRelativePath(project.Root, full));
		}

		/// <summary>What F5 starts: the "start" or "dev" script, else the package.json "main" file, else null.</summary>
		public static NodeCommand CreateDefaultCommand(NodeProject project, Func<string, string> findExecutable = null, string nodeExecutable = null)
		{
			if (project == null)
				return null;
			foreach (string name in DefaultScriptNames)
				if (project.Scripts.Any(s => s.Name == name))
					return CreateScriptCommand(project, name, findExecutable);
			if (!string.IsNullOrEmpty(project.Main))
				return CreateFileCommand(project, project.Main, nodeExecutable);
			return null;
		}

		/// <summary>
		/// What F5 debugs: the package.json "main" file, else the "start" or "dev" script when it is plainly
		/// <c>node &lt;file&gt; [arguments]</c>. A script that goes through a shell, a package manager or another tool cannot be
		/// attached to without guessing which child is the program, so it is not debuggable; null then.
		/// </summary>
		public static NodeDebugRequest CreateDebugRequest(NodeProject project, string nodeExecutable = null)
		{
			if (project == null)
				return null;
			string node = nodeExecutable ?? NodeRuntimeLocator.TryFindNode();
			if (node == null)
				return null;
			string file = project.Main;
			var extra = new List<string>();
			if (string.IsNullOrEmpty(file)) {
				foreach (string name in DefaultScriptNames) {
					string command = project.Scripts.FirstOrDefault(s => s.Name == name)?.Command;
					if (command != null && TrySplitPlainNodeCommand(command, out file, out extra))
						break;
					file = null;
				}
			}
			if (string.IsNullOrEmpty(file))
				return null;
			string full = Path.GetFullPath(file, project.Root);
			var arguments = new List<string> { full };
			arguments.AddRange(extra);
			return new NodeDebugRequest(project.Root, node, arguments, project.Root, "node " + Path.GetRelativePath(project.Root, full));
		}

		/// <summary>The debug request of a node "launch" configuration of launch.json; null without Node or a program.</summary>
		public static NodeDebugRequest CreateLaunchRequest(NodeProject project, LaunchConfiguration configuration, string nodeExecutable = null)
		{
			string node = nodeExecutable ?? NodeRuntimeLocator.TryFindNode();
			if (project == null || configuration == null || node == null || string.IsNullOrEmpty(configuration.Program))
				return null;
			string cwd = string.IsNullOrEmpty(configuration.Cwd) ? project.Root : Path.GetFullPath(configuration.Cwd, project.Root);
			string program = Path.GetFullPath(configuration.Program, cwd);
			var arguments = new List<string>(configuration.RuntimeArgs) { program };
			arguments.AddRange(configuration.Args);
			return new NodeDebugRequest(project.Root, node, arguments, cwd, configuration.Name, configuration.Env);
		}

		// "node server.js --port 3000": words separated by spaces, nothing a shell would interpret.
		static bool TrySplitPlainNodeCommand(string command, out string file, out List<string> arguments)
		{
			file = null;
			arguments = new List<string>();
			var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (words.Length < 2 || words[0] != "node" || command.IndexOfAny("\\\"'`$&|;<>()*?~%".ToCharArray()) >= 0)
				return false;
			if (words[1].StartsWith("-"))
				return false; // node options (--require, --inspect, ...) change how the program starts: leave those to a plain run
			file = words[1];
			arguments = words.Skip(2).ToList();
			return true;
		}

		// A .cmd shim (npm on Windows) is not an executable CreateProcess can start directly.
		static NodeCommand Wrap(string program, string[] arguments, string workingDirectory, string description)
		{
			if (OperatingSystem.IsWindows() && program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
				return new NodeCommand("cmd.exe", new[] { "/c", program }.Concat(arguments).ToArray(), workingDirectory, description);
			return new NodeCommand(program, arguments, workingDirectory, description);
		}

		static string FindPackageManager(string manager)
		{
			string name = OperatingSystem.IsWindows() ? manager + (manager == "bun" ? ".exe" : ".cmd") : manager;
			foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)) {
				if (string.IsNullOrEmpty(directory))
					continue;
				string candidate = Path.Combine(directory, name);
				if (File.Exists(candidate))
					return candidate;
			}
			// npm sits next to node when only node's own folder is known (nvm, a Homebrew keg, an unpacked archive).
			string node = NodeRuntimeLocator.TryFindNode();
			string beside = node == null ? null : Path.Combine(Path.GetDirectoryName(node), name);
			return beside != null && File.Exists(beside) ? beside : null;
		}

		/// <summary>
		/// Starts <paramref name="command"/> and writes its output to the Build output category. Throws
		/// <see cref="WorkspaceNotTrustedException"/> in Restricted Mode, before any process exists.
		/// </summary>
		public static async Task<int> RunAsync(NodeCommand command)
		{
			if (command == null)
				throw new ArgumentNullException(nameof(command));
			WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
			using var runner = new ProcessRunner { WorkingDirectory = command.WorkingDirectory };
			return await runner.RunInOutputPadAsync(TaskService.BuildMessageViewCategory, command.Program, command.Arguments.ToArray());
		}

		/// <summary>
		/// F5 / double-click entry for the open folder workspace: tells the user why when nothing can run, and when the
		/// workspace is restricted. Returns false when nothing was started.
		/// </summary>
		public static bool TryRun(string root, string scriptName = null)
		{
			var project = NodeProject.Load(root);
			if (project == null)
				return false;
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return false;
			}
			NodeCommand command;
			try {
				command = scriptName != null ? CreateScriptCommand(project, scriptName) : CreateDefaultCommand(project);
			} catch (ArgumentException ex) {
				SD.MessageService.ShowError(ex.Message);
				return false;
			}
			if (command == null) {
				SD.MessageService.ShowError(scriptName != null || project.Scripts.Count > 0 || !string.IsNullOrEmpty(project.Main)
					? "Node or the package manager (" + project.PackageManager + ") was not found. Put it on PATH or set OD_NODE_BIN."
					: "package.json has no \"start\" or \"dev\" script and no \"main\" file to run.");
				return false;
			}
			_ = RunAndReportAsync(command);
			return true;
		}

		/// <summary>
		/// F5 with the debugger: starts the main file or plain <c>node</c> start script under the inspector. Falls back to a plain
		/// run, saying so, when no debugger add-in is installed or the target cannot be debugged.
		/// </summary>
		public static bool TryDebug(string root)
		{
			var project = NodeProject.Load(root);
			if (project == null)
				return false;
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return false;
			}
			var starter = NodeDebug.Starter;
			// A launch.json (VS Code's file) says what to debug; without a usable configuration the main file or start script does.
			var configurations = LaunchConfigurations.Load(root, out string launchError);
			if (launchError != null)
				OutputChannel.Write("Build", launchError);
			var chosen = LaunchConfigurations.Choose(configurations);
			if (chosen != null && chosen.IsBrowser && BrowserDebug.Starter is { } browserStarter) {
				_ = StartBrowserAndReportAsync(browserStarter, chosen, root);
				return true;
			}
			var request = starter == null ? null : chosen != null && chosen.IsNode ? CreateLaunchRequest(project, chosen) : CreateDebugRequest(project);
			if (request == null) {
				OutputChannel.Write("Build", "Nothing to debug here (needs a package.json \"main\" file or a plain \"node <file>\" start script, and Node on PATH): running without the debugger.");
				return TryRun(root);
			}
			_ = StartDebugAndReportAsync(starter, request);
			return true;
		}

		static async Task StartBrowserAndReportAsync(Func<LaunchConfiguration, string, Task> starter, LaunchConfiguration configuration, string root)
		{
			try {
				await starter(configuration, root).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not debug '" + configuration.Name + "'.", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError("Could not debug '" + configuration.Name + "': " + ex.Message)).FireAndForget();
			}
		}

		static async Task StartDebugAndReportAsync(Func<NodeDebugRequest, Task> starter, NodeDebugRequest request)
		{
			try {
				await starter(request).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not debug '" + request.Description + "'.", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError("Could not debug '" + request.Description + "': " + ex.Message)).FireAndForget();
			}
		}

		static async Task RunAndReportAsync(NodeCommand command)
		{
			try {
				await RunAsync(command).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not run '" + command.Description + "'.", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError("Could not run '" + command.Description + "': " + ex.Message)).FireAndForget();
			}
		}
	}
}
