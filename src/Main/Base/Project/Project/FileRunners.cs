using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>An extension's <see cref="FileRunner"/>, which may run in the extension's own process.</summary>
	public sealed class ExtensionFileRunner
	{
		/// <summary>The AddIn tree path of the FileRunner codons.</summary>
		public const string AddInPath = "/SharpDevelop/Workbench/FileRunners";

		/// <summary>Has a runner start a file; installed at startup next to the debug configuration factory.</summary>
		public static Func<Type, FileRunContext, CancellationToken, Task> StartFactory { get; set; }

		readonly Func<Type> findType;

		public ExtensionFileRunner(Func<Type> findType, string extensions)
		{
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			Extensions = (extensions ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
		}

		/// <summary>The file name extensions it runs, with their dot.</summary>
		public IReadOnlyList<string> Extensions { get; }

		public bool CanRun(string file) => !string.IsNullOrEmpty(file) && Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

		public Task StartAsync(FileRunContext context)
		{
			var factory = StartFactory ?? throw new InvalidOperationException("The IDE cannot run extensions' file runners.");
			return factory(findType(), context, CancellationToken.None);
		}
	}

	/// <summary>
	/// Single files that run by themselves: C# file-based apps (<see cref="FileBasedAppRunner"/>), built into the IDE, and the
	/// files extensions run with a <see cref="FileRunner"/>, such as PowerShell scripts. Both take arguments and variables from
	/// <c>&lt;name&gt;.run.json</c> beside the file and the profile the user chose. See doc/technotes/file-based-apps.md.
	/// </summary>
	public static class FileRunners
	{
		/// <summary>The extensions' runners.</summary>
		public static IReadOnlyList<ExtensionFileRunner> All()
			=> AddInTree.BuildItems<ExtensionFileRunner>(ExtensionFileRunner.AddInPath, null, false);

		/// <summary>Whether F5 can start <paramref name="file"/> itself. The C# rule comes first, so no extension takes a C# file.</summary>
		public static bool CanRun(string file, IEnumerable<ExtensionFileRunner> runners)
			=> IsCSharp(file) ? FileBasedApps.IsEntryPoint(file) : File.Exists(file) && runners.Any(r => r.CanRun(file));

		static bool IsCSharp(string file) => file != null && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// The files at the top level of <paramref name="directory"/> F5 can start, in ordinal order. None when it holds a project or
		/// solution: its scripts then build or deploy that project, and F5 must not start one the user did not open.
		/// </summary>
		public static IReadOnlyList<string> Find(string directory, IReadOnlyCollection<ExtensionFileRunner> runners)
		{
			var apps = FileBasedApps.FindEntryPoints(directory);
			if (runners.Count == 0 || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || FileBasedApps.HasProjectOrSolution(directory))
				return apps;
			var scripts = FolderWorkspace.FindProjectFiles(directory, runners.SelectMany(r => r.Extensions).ToArray()).Where(file => !IsCSharp(file));
			return apps.Concat(scripts).OrderBy(file => file, StringComparer.Ordinal).ToArray();
		}

		/// <summary>
		/// The launch profiles <paramref name="file"/> can run with. An <c>Executable</c> profile names a program of its own, which
		/// only the .NET SDK runs, so other files have none of those.
		/// </summary>
		public static IReadOnlyList<FileBasedAppLaunchProfile> LaunchProfiles(string file, IReadOnlyList<FileBasedAppLaunchProfile> profiles)
			=> IsCSharp(file) ? profiles : profiles.Where(p => !p.IsExecutable).ToArray();

		/// <summary>What the runner of <paramref name="file"/> is given with <paramref name="profile"/>, or without one (null).</summary>
		public static FileRunContext CreateContext(string file, bool debug, FileBasedAppLaunchProfile profile)
		{
			string directory = Path.GetDirectoryName(file);
			return new FileRunContext(file, string.IsNullOrEmpty(profile?.WorkingDirectory) ? directory : Path.GetFullPath(Path.Combine(directory, profile.WorkingDirectory)), debug) {
				Arguments = profile?.CommandLineArgs,
				Environment = profile?.Environment,
			};
		}

		/// <summary>
		/// F5 (<paramref name="debug"/>) or Ctrl+F5 for <paramref name="file"/>. Tells the user why when it cannot start, and
		/// returns false then; fails when nothing runs files of this kind.
		/// </summary>
		public static bool Start(string file, bool debug)
		{
			SD.MainThread.VerifyAccess();
			if (IsCSharp(file) && FileBasedApps.IsEntryPoint(file))
				return debug ? FileBasedAppRunner.TryDebug(file) : FileBasedAppRunner.TryRun(file);
			var runner = IsCSharp(file) ? null : All().FirstOrDefault(r => r.CanRun(file));
			if (runner == null)
				throw new InvalidOperationException("Nothing in the IDE runs " + Path.GetFileName(file) + ".");
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return false;
			}
			SaveAllFiles.SaveAll();
			FileBasedAppLaunchProfile profile;
			string settings = FileBasedAppRunner.LaunchSettingsFile(file);
			try {
				// Unlike the menu, a run must not pass over settings it cannot read: the script would start without its arguments.
				var profiles = File.Exists(settings) ? FileBasedAppRunner.ParseLaunchProfiles(File.ReadAllText(settings)) : Array.Empty<FileBasedAppLaunchProfile>();
				profile = FileBasedAppRunner.EffectiveLaunchProfile(LaunchProfiles(file, profiles), FileBasedAppRunner.StoredLaunchProfile(file));
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) {
				SD.MessageService.ShowError(StringParser.Format("${res:FileBasedApp.ReadFailed}", Path.GetFileName(settings), ex.Message));
				return false;
			}
			StartAndReportAsync(runner, CreateContext(file, debug, profile)).FireAndForget();
			return true;
		}

		static async Task StartAndReportAsync(ExtensionFileRunner runner, FileRunContext context)
		{
			try {
				await runner.StartAsync(context).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not start " + context.FilePath + ".", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError(StringParser.Format(context.Debug ? "${res:FileBasedApp.DebugError}" : "${res:FileBasedApp.RunError}",
					Path.GetFileName(context.FilePath), Extensibility.ExtensionCustomTool.GetFailureMessage(ex)))).FireAndForget();
			}
		}
	}

	/// <summary>Creates the IDE's view of an extension's file runner.</summary>
	/// <attribute name="class" use="required">Name of the FileRunner class.</attribute>
	/// <attribute name="extensions" use="required">Semicolon-separated file name extensions, with their dot, it runs.</attribute>
	/// <usage>Only in /SharpDevelop/Workbench/FileRunners</usage>
	/// <returns>An ExtensionFileRunner.</returns>
#pragma warning disable OD0001 // The IDE's own codon, written by the manifest generator.
	public sealed class FileRunnerDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new ExtensionFileRunner(
				() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of file runner " + codon.Id),
				codon.Properties["extensions"]);
		}
	}
}
