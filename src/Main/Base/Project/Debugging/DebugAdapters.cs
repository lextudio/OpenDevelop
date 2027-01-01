using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>
	/// A Debug Adapter Protocol adapter to debug through, as an extension asks for it
	/// (<c>Shell().StartDebugAdapterAsync</c>). <see cref="Configuration"/> is the JSON object of the launch or attach request.
	/// </summary>
	public sealed record DebugAdapterRequest(string Name, string Executable, IReadOnlyList<string> Arguments, string Configuration)
	{
		public string Request { get; init; } = "launch";
		public string AdapterId { get; init; } = "opendevelop";
		public string WorkingDirectory { get; init; }
		public IReadOnlyDictionary<string, string> Environment { get; init; }
		/// <summary>The extensions of the files whose breakpoints the adapter gets; null for every file.</summary>
		public IReadOnlyList<string> BreakpointExtensions { get; init; }

		/// <summary>
		/// The host's own checks of what an extension sent (ArgumentException): an extension's library validates the launch
		/// too, but an add-in host connection is not trusted to have done so.
		/// </summary>
		public void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("A debug adapter's executable must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("A debug adapter's arguments cannot be null.");
			if (Request != "launch" && Request != "attach")
				throw new ArgumentException("A debug adapter is started with \"launch\" or \"attach\", not " + Request + ".");
			if (string.IsNullOrWhiteSpace(AdapterId))
				throw new ArgumentException("A debug adapter needs an adapter id.");
			if (!string.IsNullOrEmpty(WorkingDirectory) && !Path.IsPathFullyQualified(WorkingDirectory))
				throw new ArgumentException("A debug adapter's working directory must be a full path: " + WorkingDirectory);
			if (Environment != null && Environment.Any(e => string.IsNullOrEmpty(e.Key) || e.Value == null))
				throw new ArgumentException("A debug adapter's environment has an empty name or a null value.");
			if (BreakpointExtensions != null && BreakpointExtensions.Any(e => string.IsNullOrEmpty(e) || e[0] != '.' || e.Length < 2))
				throw new ArgumentException("Breakpoint extensions start with a dot, such as \".py\".");
			JsonNode configuration;
			try {
				configuration = JsonNode.Parse(Configuration ?? "");
			} catch (System.Text.Json.JsonException ex) {
				throw new ArgumentException("A debug configuration is not JSON: " + ex.Message);
			}
			if (configuration is not JsonObject)
				throw new ArgumentException("A debug configuration must be a JSON object.");
		}
	}

	/// <summary>
	/// A .NET program to debug where <see cref="Executable"/> runs commands, such as in a container, as an extension asks for it
	/// (<c>Shell().StartDotNetDebuggingAsync</c>). Its paths other than <see cref="Executable"/> are those of that environment.
	/// </summary>
	public sealed record DotNetDebugRequest(string Name, string Executable, IReadOnlyList<string> Arguments, string AdapterFolder, string Program)
	{
		public string DotNetHost { get; init; } = "dotnet";
		public IReadOnlyList<string> ProgramArguments { get; init; }
		public string WorkingDirectory { get; init; }
		public IReadOnlyDictionary<string, string> Environment { get; init; }
		/// <summary>The project, on this machine, whose build output <see cref="Program"/> is, for Hot Reload; null for none.</summary>
		public string ProjectPath { get; init; }
		/// <summary>Variables for <see cref="Executable"/> itself, on this machine and on top of the IDE's own; null or empty for none.</summary>
		public IReadOnlyDictionary<string, string> ToolEnvironment { get; init; }

		/// <summary>The host's own checks of what an extension sent (ArgumentException), as <see cref="DebugAdapterRequest.Validate"/>.</summary>
		public void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("The program that runs the debug adapter must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null) || ProgramArguments?.Any(a => a == null) == true)
				throw new ArgumentException("Arguments cannot be null.");
			if (string.IsNullOrWhiteSpace(AdapterFolder) || string.IsNullOrWhiteSpace(Program) || string.IsNullOrWhiteSpace(DotNetHost))
				throw new ArgumentException("A .NET debug session needs the adapter's folder, the program and the dotnet command of its environment.");
			if (ProjectPath != null && !Path.IsPathFullyQualified(ProjectPath))
				throw new ArgumentException("A project must be a full path: " + ProjectPath);
			if (Environment != null && Environment.Any(e => string.IsNullOrEmpty(e.Key) || e.Value == null))
				throw new ArgumentException("A program's environment has an empty name or a null value.");
			if (ToolEnvironment != null && ToolEnvironment.Any(e => string.IsNullOrEmpty(e.Key) || e.Key.Contains('=') || e.Value == null))
				throw new ArgumentException("The environment of the program that runs the debug adapter has an invalid name or a null value.");
		}

		/// <summary>The whole command line that runs the adapter, whose files are in <paramref name="adapterFolder"/> on this machine.</summary>
		public IReadOnlyList<string> AdapterCommand(string adapterFolder, string adapterAssembly)
			=> Arguments.Select(a => a.Replace(OpenDevelop.Extensibility.Shell.DotNetDebugLaunch.AdapterFolderVariable, adapterFolder, StringComparison.Ordinal))
				.Concat(new[] { DotNetHost, AdapterFolder.TrimEnd('/') + "/" + adapterAssembly, "--interpreter=vscode" }).ToArray();
	}

	/// <summary>
	/// A running .NET program to attach to where <see cref="Executable"/> runs commands, such as in a container, as an extension asks
	/// for it (<c>Shell().AttachDotNetDebuggerAsync</c>). Its paths other than <see cref="Executable"/> are those of that environment.
	/// </summary>
	public sealed record DotNetAttachRequest(string Name, string Executable, IReadOnlyList<string> Arguments, string AdapterFolder, int ProcessId)
	{
		public string DotNetHost { get; init; } = "dotnet";
		/// <summary>Variables for <see cref="Executable"/> itself, on this machine and on top of the IDE's own; null or empty for none.</summary>
		public IReadOnlyDictionary<string, string> ToolEnvironment { get; init; }

		/// <summary>The host's own checks of what an extension sent (ArgumentException), as <see cref="DebugAdapterRequest.Validate"/>.</summary>
		public void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("The program that runs the debug adapter must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("Arguments cannot be null.");
			if (string.IsNullOrWhiteSpace(AdapterFolder) || string.IsNullOrWhiteSpace(DotNetHost))
				throw new ArgumentException("A .NET debug session needs the adapter's folder and the dotnet command of its environment.");
			if (ProcessId <= 0)
				throw new ArgumentException("Not a process id: " + ProcessId);
			if (ToolEnvironment != null && ToolEnvironment.Any(e => string.IsNullOrEmpty(e.Key) || e.Key.Contains('=') || e.Value == null))
				throw new ArgumentException("The environment of the program that runs the debug adapter has an invalid name or a null value.");
		}

		/// <summary>The whole command line that runs the adapter.</summary>
		public IReadOnlyList<string> AdapterCommand(string adapterFolder, string adapterAssembly)
			=> Arguments.Concat(new[] { DotNetHost, AdapterFolder.TrimEnd('/') + "/" + adapterAssembly, "--interpreter=vscode" }).ToArray();
	}

	/// <summary>Starts a debug adapter session; set by the debugger add-in, null without one.</summary>
	public static class DebugAdapters
	{
		/// <summary>Completes once the adapter accepted the configuration; it runs as the current <see cref="ExternalDebugSessions"/> session.</summary>
		public static Func<DebugAdapterRequest, Task> Starter { get; set; }

		/// <summary>As <see cref="Starter"/>, but completes when the session has ended, with the program's exit code if the adapter told it. Canceling stops the session.</summary>
		public static Func<DebugAdapterRequest, System.Threading.CancellationToken, Task<int?>> Runner { get; set; }

		/// <summary>Debugs a .NET program in another environment with the IDE's .NET debugger; completes once the program runs.</summary>
		public static Func<DotNetDebugRequest, Task> DotNetStarter { get; set; }

		/// <summary>Attaches the IDE's .NET debugger to a program in another environment; completes once the program has answered.</summary>
		public static Func<DotNetAttachRequest, Task> DotNetAttacher { get; set; }

		/// <summary>Makes a folder with the .NET debug adapter's files for Linux on an architecture (<c>arm64</c>, <c>x64</c>), and names its content.</summary>
		public static Func<string, Task<(string Folder, string Version)>> DotNetAdapterPreparer { get; set; }
	}
}
