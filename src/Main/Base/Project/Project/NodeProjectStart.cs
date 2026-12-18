using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>What F5 or Ctrl+F5 does with a Node project (<c>.nodeproj</c>, <c>Sdk="OpenDevelop.Node.Sdk"</c>).</summary>
	public enum NodeProjectStartKind
	{
		/// <summary>Nothing can start; <see cref="NodeProjectStartPlan.Message"/> says why.</summary>
		Nothing,
		/// <summary>Debug a browser configuration of the project's <c>.vscode/launch.json</c>.</summary>
		DebugBrowser,
		/// <summary>Debug a Node program: a node configuration of launch.json, the package.json "main" file or a plain <c>node &lt;file&gt;</c> script.</summary>
		DebugNode,
		/// <summary>Run the project's <c>StartupCommand</c> in the integrated terminal.</summary>
		Terminal,
	}

	/// <summary>The program to start in the integrated terminal for a Node project.</summary>
	/// <param name="Environment">Variables on top of the IDE's: PATH with the folder of Node first, so a shell started from the Dock finds it.</param>
	public sealed record NodeProjectTerminalCommand(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, string Title,
		IReadOnlyDictionary<string, string> Environment);

	/// <summary>The outcome of <see cref="NodeProjectStart.Plan"/>.</summary>
	/// <param name="Message">Why nothing starts, or why a debug start runs without the debugger; null otherwise.</param>
	public sealed record NodeProjectStartPlan(NodeProjectStartKind Kind, LaunchConfiguration Browser = null, NodeDebugRequest Debug = null,
		NodeProjectTerminalCommand Terminal = null, string Message = null);

	/// <summary>
	/// Decides how a Node project starts. Pure: reading the project and running anything is the launcher's job. F5 debugs what
	/// can be debugged the way the folder workspace does (launch.json first, then the "main" file or a plain node script);
	/// everything else, and Ctrl+F5, runs the project's <c>StartupCommand</c> in the integrated terminal, where a dev server
	/// keeps running and can be stopped.
	/// </summary>
	public static class NodeProjectStart
	{
		/// <summary>The SDK a Node project names.</summary>
		public const string SdkName = "OpenDevelop.Node.Sdk";

		/// <summary>The project type GUID of <c>.nodeproj</c> (the SDK's <c>DefaultProjectTypeGuid</c>).</summary>
		public static readonly Guid ProjectTypeGuid = new Guid("{3DE54B07-0B80-49DB-AA9F-D3A7E376647A}");

		/// <summary>The MSBuild property, and the environment variable MSBuild reads it from, naming the folder of Node.</summary>
		public const string NodeToolsPathName = "NodeToolsPath";

		/// <param name="projectFolder">The folder holding the <c>.nodeproj</c> (and its package.json).</param>
		/// <param name="startupCommand">The project's evaluated <c>StartupCommand</c>.</param>
		/// <param name="nodeToolsPath">The folder of Node, put first on the terminal's PATH; null to leave PATH alone.</param>
		/// <param name="debug">F5 (true) or Ctrl+F5 (false).</param>
		/// <param name="configurations">The project's launch.json configurations; empty when it has none.</param>
		/// <param name="project">The project's package.json; null when it has none.</param>
		/// <param name="canDebugNode">Whether a Node debugger is installed (<see cref="NodeDebug.Starter"/>).</param>
		/// <param name="canDebugBrowser">Whether a browser debugger is installed (<see cref="BrowserDebug.Starter"/>).</param>
		/// <param name="nodeExecutable">Node's full path; null when it was not found.</param>
		/// <param name="isWindows">Whether the terminal command is for cmd.exe rather than /bin/sh.</param>
		public static NodeProjectStartPlan Plan(string projectFolder, string startupCommand, string nodeToolsPath, bool debug,
			IReadOnlyList<LaunchConfiguration> configurations, NodeProject project, bool canDebugNode, bool canDebugBrowser,
			string nodeExecutable, bool isWindows)
		{
			if (string.IsNullOrEmpty(projectFolder))
				throw new ArgumentNullException(nameof(projectFolder));
			string note = null;
			if (debug) {
				var chosen = LaunchConfigurations.Choose(configurations ?? Array.Empty<LaunchConfiguration>());
				if (chosen != null && chosen.IsBrowser && canDebugBrowser)
					return new NodeProjectStartPlan(NodeProjectStartKind.DebugBrowser, Browser: chosen);
				if (canDebugNode && nodeExecutable != null && project != null) {
					var request = chosen != null && chosen.IsNode
						? NodeScriptRunner.CreateLaunchRequest(project, chosen, nodeExecutable)
						: NodeScriptRunner.CreateDebugRequest(project, nodeExecutable);
					if (request != null)
						return new NodeProjectStartPlan(NodeProjectStartKind.DebugNode, Debug: request);
				}
				note = !canDebugNode && !canDebugBrowser
					? "No debugger for Node projects is installed: running without the debugger."
					: "Nothing to debug here (add a .vscode/launch.json configuration, a package.json \"main\" file or a plain \"node <file>\" start script): running without the debugger.";
			}
			if (string.IsNullOrWhiteSpace(startupCommand))
				return new NodeProjectStartPlan(NodeProjectStartKind.Nothing,
					Message: "The project has no StartupCommand and its package.json no \"start\", \"dev\" or \"server\" script: there is nothing to start.");
			return new NodeProjectStartPlan(NodeProjectStartKind.Terminal,
				Terminal: CreateTerminalCommand(projectFolder, startupCommand.Trim(), nodeToolsPath, isWindows), Message: note);
		}

		/// <summary><paramref name="command"/> through the platform's shell, in <paramref name="projectFolder"/>.</summary>
		public static NodeProjectTerminalCommand CreateTerminalCommand(string projectFolder, string command, string nodeToolsPath, bool isWindows)
		{
			var environment = new Dictionary<string, string>();
			if (!string.IsNullOrEmpty(nodeToolsPath)) {
				char separator = isWindows ? ';' : ':';
				string path = System.Environment.GetEnvironmentVariable("PATH") ?? "";
				if (!path.Split(separator).Contains(nodeToolsPath, isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
					environment["PATH"] = path.Length == 0 ? nodeToolsPath : nodeToolsPath + separator + path;
			}
			string title = Path.GetFileName(Path.TrimEndingDirectorySeparator(projectFolder)) + ": " + command;
			return isWindows
				? new NodeProjectTerminalCommand("cmd.exe", new[] { "/d", "/c", command }, projectFolder, title, environment)
				: new NodeProjectTerminalCommand("/bin/sh", new[] { "-c", command }, projectFolder, title, environment);
		}

		/// <summary>
		/// The folder of the Node the IDE found, to publish as the <see cref="NodeToolsPathName"/> environment variable, which
		/// MSBuild reads as a property in this process's evaluations and in the builds it starts. Null when the user set the
		/// variable already or Node was not found.
		/// </summary>
		public static string NodeToolsPathToPublish(string existingValue, string nodeExecutable)
		{
			if (!string.IsNullOrEmpty(existingValue) || string.IsNullOrEmpty(nodeExecutable))
				return null;
			return Path.GetDirectoryName(nodeExecutable);
		}
	}
}
