using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Shell
{
	/// <summary>The kinds of file a <see cref="FileRunner"/> runs.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class FileRunnerConfiguration
	{
		/// <param name="extensions">The file name extensions with their dot, such as <c>.ps1</c>; case does not matter.</param>
		public FileRunnerConfiguration(params string[] extensions)
		{
			if (extensions == null || extensions.Length == 0
				|| extensions.Any(e => e == null || e.Length < 2 || e[0] != '.' || e.IndexOfAny([';', '/', '\\', ' ']) >= 0))
				throw new ArgumentException("A file runner needs the extensions, with their dot, of the files it runs.", nameof(extensions));
			Extensions = extensions.ToArray();
		}

		public IReadOnlyList<string> Extensions { get; }
	}

	/// <summary>A file the user started with F5 or Ctrl+F5.</summary>
	/// <param name="FilePath">The file's full path; it has been saved.</param>
	/// <param name="WorkingDirectory">The full path of the folder to run it in: the launch profile's, else the file's own.</param>
	/// <param name="Debug">Whether to debug it (F5) or only run it (Ctrl+F5).</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record FileRunContext(string FilePath, string WorkingDirectory, bool Debug)
	{
		/// <summary>
		/// The command line of the launch profile in <c>&lt;name&gt;.run.json</c> beside the file, as written there; it may be
		/// empty. Null when the file has no such profile, so that the runner can use a default of its own.
		/// </summary>
		public string? Arguments { get; init; }

		/// <summary>The launch profile's environment variables, to add to the IDE's; null or empty adds none.</summary>
		public IReadOnlyDictionary<string, string>? Environment { get; init; }
	}

	/// <summary>
	/// Runs and debugs single files of some kinds, such as scripts, that need no project. F5 and Ctrl+F5 of a folder workspace
	/// start the active file when a runner takes it, else the only such file at the top of the folder. The IDE saves the
	/// documents, checks that the workspace is trusted to run programs and reads the chosen launch profile; the runner usually
	/// opens a terminal (<see cref="ShellExtensibility.OpenTerminalAsync"/>) or starts a debug adapter
	/// (<see cref="ShellExtensibility.StartDebugAdapterAsync"/>). A command of the extension starts a file the same way with
	/// <see cref="ShellExtensibility.StartFileAsync"/>.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class FileRunner : ExtensionPart
	{
		public abstract FileRunnerConfiguration FileRunnerConfiguration { get; }

		/// <summary>
		/// Runs or debugs the file; completes when it was started, not when it ends. An exception is shown to the user as the
		/// reason why nothing was started.
		/// </summary>
		public abstract Task StartAsync(FileRunContext context, CancellationToken cancellationToken);
	}
}
