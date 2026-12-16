using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Workspaces
{
	/// <summary>Which projects a <see cref="ProjectLauncher"/> starts: those that name one of these NuGet packages or MSBuild SDKs.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class ProjectLauncherConfiguration
	{
		/// <param name="packagesOrSdks">
		/// Package ids of the project file's <c>PackageReference</c> items, or names of its SDKs without a version.
		/// </param>
		public ProjectLauncherConfiguration(params string[] packagesOrSdks)
		{
			if (packagesOrSdks == null || packagesOrSdks.Length == 0 || packagesOrSdks.Any(p => string.IsNullOrWhiteSpace(p) || p.IndexOfAny(new[] { ';', '/' }) >= 0))
				throw new ArgumentException("A project launcher needs the packages or SDKs of its projects.", nameof(packagesOrSdks));
			PackagesOrSdks = packagesOrSdks.ToArray();
		}

		public IReadOnlyList<string> PackagesOrSdks { get; }
	}

	/// <summary>A start of a project that a <see cref="ProjectLauncher"/> may take over.</summary>
	/// <param name="ProjectPath">The project file's full path.</param>
	/// <param name="Debug">True for F5, false for Ctrl+F5.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ProjectLaunchContext(string ProjectPath, bool Debug)
	{
		/// <summary>The full paths of the solution's projects that have an enabled breakpoint in one of their files.</summary>
		public IReadOnlyList<string> ProjectsWithBreakpoints { get; init; } = Array.Empty<string>();
	}

	/// <summary>
	/// Starts a kind of project in its own way when the user presses F5 or Ctrl+F5, for example one that runs other projects
	/// too. The IDE has built the project by then. What the launcher starts with
	/// <see cref="WorkspacesExtensibility.StartProjectSessionAsync"/> is one run for the user: while a session of it lives, F5
	/// starts nothing else and Stop ends them all.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class ProjectLauncher : ExtensionPart
	{
		public abstract ProjectLauncherConfiguration ProjectLauncherConfiguration { get; }

		/// <summary>
		/// Starts the project; completes when it was started, not when it ends. False leaves the start to the IDE. An
		/// exception is shown to the user as the reason why the project was not started.
		/// </summary>
		public abstract Task<bool> LaunchAsync(ProjectLaunchContext context, CancellationToken cancellationToken);
	}

	/// <summary>A project of the open solution to start as it was built, without building it.</summary>
	/// <param name="ProjectPath">The project file's full path.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ProjectSessionRequest(string ProjectPath)
	{
		/// <summary>Runs it under the IDE's debugger, which debugs one program at a time.</summary>
		public bool Debug { get; init; }

		/// <summary>Applies a profile of the project's <c>launchSettings.json</c>.</summary>
		public bool UseLaunchProfile { get; init; } = true;

		/// <summary>That profile's name; null for the one the IDE has selected for the project. No profile is applied when none has the name.</summary>
		public string? LaunchProfile { get; init; }

		/// <summary>The program's arguments, replacing the profile's; null keeps those.</summary>
		public IReadOnlyList<string>? Arguments { get; init; }

		/// <summary>Variables set on top of the IDE's environment and the profile's; null or empty for none.</summary>
		public IReadOnlyDictionary<string, string>? Environment { get; init; }
	}

	/// <summary>A line a project session's program wrote.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ProjectSessionOutput(string Line, bool IsError);

	/// <summary>A project that <see cref="WorkspacesExtensibility.StartProjectSessionAsync"/> started.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class ProjectSession
	{
		readonly TaskCompletionSource<int?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly IProgress<ProjectSessionOutput>? output;
		IProjectSessionHandle? handle;

		internal ProjectSession(IProgress<ProjectSessionOutput>? output)
		{
			this.output = output;
		}

		internal void Attach(IProjectSessionHandle started) => handle = started;

		internal void OnEvent(ProjectSessionEvent e)
		{
			if (e.Line != null)
				output?.Report(new ProjectSessionOutput(e.Line, e.IsError));
			if (e.HasExited)
				completion.TrySetResult(e.ExitCode);
		}

		/// <summary>The program's process id.</summary>
		public int ProcessId => handle!.ProcessId;

		/// <summary>Completes after the last output when the program has ended, with its exit code; null when that is not known.</summary>
		public Task<int?> Completion => completion.Task;

		/// <summary>Ends the program, and the debugger's session when it runs under the debugger. Does nothing when it has ended.</summary>
		public Task StopAsync(CancellationToken cancellationToken) => handle!.StopAsync(cancellationToken);
	}
}
