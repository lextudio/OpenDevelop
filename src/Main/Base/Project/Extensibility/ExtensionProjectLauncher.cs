using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>An extension's <see cref="ProjectLauncher"/>, which may run in the extension's own process, as F5 sees it.</summary>
	public sealed class ExtensionProjectLauncher
	{
		/// <summary>The AddIn tree path of the ProjectLauncher codons.</summary>
		public const string AddInPath = "/SharpDevelop/Workbench/ProjectLaunchers";

		/// <summary>Asks a launcher; installed at startup next to the inline completion factory.</summary>
		public static Func<Type, ProjectLaunchContext, CancellationToken, Task<bool>> LaunchFactory { get; set; }

		readonly Func<Type> findType;
		readonly string[] packagesOrSdks;

		public ExtensionProjectLauncher(Func<Type> findType, string packagesOrSdks)
		{
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			this.packagesOrSdks = (packagesOrSdks ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
		}

		/// <summary>Whether the launcher starts projects with these packages and SDKs. An SDK may carry a version (<c>Name/1.0</c>).</summary>
		public bool AppliesTo(ProjectFileFacts project)
			=> project.PackageReferences.Split(';').Concat(project.Sdks.Split(';').Select(sdk => sdk.Split('/')[0]))
				.Any(name => packagesOrSdks.Contains(name, StringComparer.OrdinalIgnoreCase));

		/// <summary>Whether an extension's launcher starts <paramref name="project"/>.</summary>
		public static bool HasLauncher(IProject project)
		{
			if (project?.FileName == null)
				return false;
			var launchers = AddInTree.BuildItems<ExtensionProjectLauncher>(AddInPath, null, false);
			if (launchers.Count == 0)
				return false;
			var facts = ProjectFileFacts.Read(project.FileName.ToString());
			return launchers.Any(l => l.AppliesTo(facts));
		}

		/// <summary>
		/// Offers the start of <paramref name="project"/> to the launcher for it; false when there is none. When it declines,
		/// <paramref name="start"/> starts the project as usual.
		/// </summary>
		public static bool TryLaunch(IProject project, bool debug, Action start)
		{
			var launchers = AddInTree.BuildItems<ExtensionProjectLauncher>(AddInPath, null, false);
			if (launchers.Count == 0 || LaunchFactory == null || project.FileName == null)
				return false;
			var facts = ProjectFileFacts.Read(project.FileName.ToString());
			if (launchers.FirstOrDefault(l => l.AppliesTo(facts)) is not { } launcher)
				return false;
			launcher.LaunchAsync(project, debug, start).FireAndForget();
			return true;
		}

		async Task LaunchAsync(IProject project, bool debug, Action start)
		{
			try {
				var context = new ProjectLaunchContext(project.FileName.ToString(), debug) { ProjectsWithBreakpoints = GetProjectsWithBreakpoints() };
				if (!await LaunchFactory(findType(), context, CancellationToken.None))
					start();
			} catch (Exception ex) {
				LoggingService.Warn("Unable to start " + project.Name, ex);
				SD.MessageService.ShowError("Unable to start " + project.Name + ": " + ExtensionCustomTool.GetFailureMessage(ex));
			}
		}

		static IReadOnlyList<string> GetProjectsWithBreakpoints()
			=> SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark { IsEnabled: true } && b.FileName != null)
				.Select(b => SD.ProjectService.FindProjectContainingFile(b.FileName)?.FileName?.ToString())
				.Where(path => path != null).Distinct().ToArray();
	}

	/// <summary>Creates the IDE's view of an extension's project launcher.</summary>
	/// <attribute name="class" use="required">Name of the ProjectLauncher class.</attribute>
	/// <attribute name="packagesOrSdks" use="required">Semicolon-separated NuGet packages or SDKs, one of which a project must name.</attribute>
	/// <usage>Only in /SharpDevelop/Workbench/ProjectLaunchers</usage>
	/// <returns>An ExtensionProjectLauncher.</returns>
#pragma warning disable OD0001 // The IDE's own codon, written by the manifest generator.
	public sealed class ProjectLauncherDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new ExtensionProjectLauncher(
				() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of project launcher " + codon.Id),
				codon.Properties["packagesOrSdks"]);
		}
	}
}
