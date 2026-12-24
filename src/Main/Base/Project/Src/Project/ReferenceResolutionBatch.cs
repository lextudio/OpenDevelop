// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// The pure parts of batched reference resolution (IBatchAssemblyReferenceResolver,
	/// doc/technotes/fast-mode.md): grouping projects by the global.json that governs them, the
	/// traversal project one batch runs, and reading its per-project output back. Kept apart from
	/// the engine so they can be tested without MSBuild or an IDE.
	/// </summary>
	public static class ReferenceResolutionBatch
	{
		/// <summary>The nearest directory above <paramref name="projectFile"/> holding a global.json, or null.</summary>
		public static string GlobalJsonDirectory(string projectFile)
		{
			for (var directory = Path.GetDirectoryName(projectFile); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory)) {
				if (File.Exists(Path.Combine(directory, "global.json")))
					return directory;
			}
			return null;
		}

		/// <summary>
		/// Where a batch's traversal project is written. It must sit under the global.json its projects
		/// use (msbuild-sdks pins are read from the entry project's directory). The solution's own .od
		/// folder - where the language-service and up-to-date caches already live - qualifies whenever
		/// the solution itself sees that global.json, so everything OpenDevelop writes for a solution
		/// stays in that one folder. Only a batch with its own global.json below or beside the solution
		/// falls back to the .od folder next to that global.json; with no global.json the temp folder.
		/// </summary>
		public static string ScratchDirectory(string solutionFile, string globalJsonDirectory)
		{
			if (globalJsonDirectory == null)
				return Path.GetTempPath();
			if (!string.IsNullOrEmpty(solutionFile)
				&& string.Equals(GlobalJsonDirectory(solutionFile), globalJsonDirectory, StringComparison.Ordinal))
				return Path.Combine(Path.GetDirectoryName(solutionFile), ".od");
			return Path.Combine(globalJsonDirectory, ".od");
		}

		/// <summary>
		/// Resolves <paramref name="projects"/> one batch per global.json directory (projects without one
		/// share a batch), the batches side by side, and merges what they return. A batch that returns
		/// null failed as a whole: its projects are simply missing from the result, so the caller
		/// resolves them one by one - other batches are not affected.
		/// </summary>
		public static Dictionary<TProject, IReadOnlyList<string>> ResolveInGlobalJsonBatches<TProject>(
			IReadOnlyList<TProject> projects, Func<TProject, string> projectFile,
			Func<string, IReadOnlyList<TProject>, IReadOnlyDictionary<TProject, IReadOnlyList<string>>> resolveBatch)
		{
			var result = new Dictionary<TProject, IReadOnlyList<string>>();
			// Groups (one per global.json) run side by side; each group's chunks run one after another,
			// so at most one MSBuild graph per group is in memory at a time.
			var groups = GroupByGlobalJson(projects, projectFile)
				.Select(group => Task.Run(() => ResolveInChunks(group.Key, group.Value, resolveBatch)))
				.ToArray();
			foreach (var group in groups) {
				foreach (var pair in group.Result)
					result[pair.Key] = pair.Value;
			}
			return result;
		}

		/// <summary>
		/// Projects per resolution process: OD_RESOLVE_BATCH_SIZE when set, else 64. One process for all of
		/// dotnet/aspire's 471 projects grew to 4 GB; a chunk's process exits before the next one starts.
		/// </summary>
		public static int ChunkSize =>
			int.TryParse(Environment.GetEnvironmentVariable("OD_RESOLVE_BATCH_SIZE"), out int size) && size > 0 ? size : 64;

		static Dictionary<TProject, IReadOnlyList<string>> ResolveInChunks<TProject>(
			string globalJsonDirectory, IReadOnlyList<TProject> projects,
			Func<string, IReadOnlyList<TProject>, IReadOnlyDictionary<TProject, IReadOnlyList<string>>> resolveBatch)
		{
			var result = new Dictionary<TProject, IReadOnlyList<string>>();
			foreach (var chunk in projects.Chunk(ChunkSize)) {
				IReadOnlyDictionary<TProject, IReadOnlyList<string>> resolved;
				try {
					resolved = resolveBatch(globalJsonDirectory, chunk);
				} catch (Exception) {
					continue; // like a null: this chunk's projects fall back to single resolution
				}
				if (resolved == null)
					continue;
				foreach (var pair in resolved)
					result[pair.Key] = pair.Value;
			}
			return result;
		}

		/// <summary>Projects grouped by <see cref="GlobalJsonDirectory"/>; the key is null for projects with none.</summary>
		public static List<KeyValuePair<string, IReadOnlyList<TProject>>> GroupByGlobalJson<TProject>(IReadOnlyList<TProject> projects, Func<TProject, string> projectFile)
		{
			return projects
				.GroupBy(project => GlobalJsonDirectory(projectFile(project)) ?? "", StringComparer.Ordinal)
				.Select(group => new KeyValuePair<string, IReadOnlyList<TProject>>(group.Key.Length == 0 ? null : group.Key, group.ToList()))
				.ToList();
		}

		public static string CreateResolveReferencesTraversal(IReadOnlyList<(string File, string TargetFramework)> projects)
			=> CreateResolveReferencesTraversal(projects.Select(project => (project.File, project.TargetFramework, (string)null)).ToList(), null);

		/// <summary>
		/// The global properties of every reference resolution. It reads the restored packages without the SDK's cache of them
		/// (obj/.../&lt;project&gt;.assets.cache), because it can run beside a build of the same project: it then reads what the last
		/// restore left, the build restores, and the cache written after that looks newer than the new restore. That build and every
		/// later one took the old packages from it, until something changed the restore again.
		/// </summary>
		public static readonly IReadOnlyList<string> GlobalProperties = new[] { "BuildingInsideVisualStudio=true", "DisablePackageAssetsCache=true" };

		/// <summary>
		/// The target file <see cref="CreateResolveReferencesTraversal(IReadOnlyList{ValueTuple{string, string, string}}, string)"/>
		/// injects through <c>CustomAfterMicrosoftCommonTargets</c> to read each project's resolved
		/// <c>Analyzer</c> items (package analyzers and source generators only exist after
		/// ResolvePackageAssets/ResolveTargetingPackAssets, and no SDK target returns them). It imports the
		/// project's own CustomAfterMicrosoftCommonTargets first, so overriding the property loses nothing.
		/// </summary>
		public const string AnalyzersTargetsContent = @"<Project>
  <Import Project=""$(ODOriginalCustomAfterMicrosoftCommonTargets)"" Condition=""'$(ODOriginalCustomAfterMicrosoftCommonTargets)' != '' And Exists('$(ODOriginalCustomAfterMicrosoftCommonTargets)')"" />
  <Target Name=""ODResolveAnalyzers"" DependsOnTargets=""ResolveReferences"" Returns=""@(Analyzer)"" />
</Project>
";

		/// <summary>
		/// The traversal, also collecting each project's <c>Analyzer</c> items as <c>ODAnalyzerPath</c> when
		/// <paramref name="analyzersTargetsFile"/> (a file holding <see cref="AnalyzersTargetsContent"/>) is
		/// given. <c>OriginalCustomAfter</c> is the project's evaluated CustomAfterMicrosoftCommonTargets.
		/// <paramref name="configurations"/> (one per project; Platform null for Any CPU) and
		/// <paramref name="solutionConfigurationContents"/> are what a build passes, so that project references
		/// resolve to where the build writes them.
		/// </summary>
		public static string CreateResolveReferencesTraversal(IReadOnlyList<(string File, string TargetFramework, string OriginalCustomAfter)> projects,
			string analyzersTargetsFile, IReadOnlyList<(string Configuration, string Platform)> configurations = null,
			string solutionConfigurationContents = null)
		{
			string Escape(string value) => System.Security.SecurityElement.Escape(value);
			string PropertiesFor(string targetFramework, string originalCustomAfter) =>
				string.Join(";", GlobalProperties) + (string.IsNullOrEmpty(targetFramework) ? "" : ";TargetFramework=" + targetFramework)
				+ (analyzersTargetsFile == null ? "" : ";CustomAfterMicrosoftCommonTargets=" + analyzersTargetsFile
					+ ";ODOriginalCustomAfterMicrosoftCommonTargets=" + originalCustomAfter);
			string ConfigurationProperties(int index)
			{
				if (configurations == null)
					return "";
				var (configuration, platform) = configurations[index];
				return ";Configuration=" + SolutionConfigurationContents.Escape(configuration)
					+ (string.IsNullOrEmpty(platform) ? "" : ";Platform=" + SolutionConfigurationContents.Escape(platform));
			}
			// Named once and referred to from each call: a copy per project would grow with the square of the solution.
			string table = solutionConfigurationContents == null ? ""
				: ";" + SolutionConfigurationContents.PropertyName + "=$(ODSolutionConfiguration)";
			var text = new StringBuilder();
			text.AppendLine("<Project>");
			if (solutionConfigurationContents != null)
				text.AppendLine("  <PropertyGroup><ODSolutionConfiguration>" + SolutionConfigurationContents.Escape(solutionConfigurationContents)
					+ "</ODSolutionConfiguration></PropertyGroup>");
			text.AppendLine("  <ItemGroup>");
			for (int i = 0; i < projects.Count; i++)
				text.AppendLine("    <ODProject Include=\"" + Escape(projects[i].File) + "\" Properties=\""
					+ Escape(PropertiesFor(projects[i].TargetFramework, projects[i].OriginalCustomAfter) + ConfigurationProperties(i)) + "\" />");
			text.AppendLine("  </ItemGroup>");
			var calls = new List<string>();
			for (int i = 0; i < projects.Count; i++) {
				// Same global properties as the parallel pass, so this is a results-cache hit.
				text.AppendLine("  <Target Name=\"R" + i + "\">");
				var properties = Escape(PropertiesFor(projects[i].TargetFramework, projects[i].OriginalCustomAfter) + ConfigurationProperties(i) + table);
				text.AppendLine("    <MSBuild Projects=\"" + Escape(projects[i].File) + "\" Targets=\"ResolveReferences\" Properties=\"" + properties
					+ "\" SkipNonexistentTargets=\"true\" ContinueOnError=\"WarnAndContinue\"><Output TaskParameter=\"TargetOutputs\" ItemName=\"_R" + i + "\" /></MSBuild>");
				text.AppendLine("    <ItemGroup><ODReferencePath Include=\"@(_R" + i + ")\" ODProject=\"" + Escape(projects[i].File) + "\" /></ItemGroup>");
				if (analyzersTargetsFile != null) {
					text.AppendLine("    <MSBuild Projects=\"" + Escape(projects[i].File) + "\" Targets=\"ODResolveAnalyzers\" Properties=\"" + properties
						+ "\" SkipNonexistentTargets=\"true\" ContinueOnError=\"WarnAndContinue\"><Output TaskParameter=\"TargetOutputs\" ItemName=\"_A" + i + "\" /></MSBuild>");
					text.AppendLine("    <ItemGroup><ODAnalyzerPath Include=\"@(_A" + i + ")\" ODProject=\"" + Escape(projects[i].File) + "\" /></ItemGroup>");
				}
				text.AppendLine("  </Target>");
				calls.Add("R" + i);
			}
			text.AppendLine("  <Target Name=\"Resolve\">");
			// Batched per distinct global-property set, since the MSBuild task's Properties apply to all.
			text.AppendLine("    <MSBuild Projects=\"@(ODProject)\" Targets=\"ResolveReferences\" Properties=\"%(ODProject.Properties)" + table + "\" BuildInParallel=\"true\" SkipNonexistentTargets=\"true\" ContinueOnError=\"WarnAndContinue\" />");
			text.AppendLine("    <CallTarget Targets=\"" + string.Join(";", calls) + "\" />");
			text.AppendLine("  </Target>");
			text.AppendLine("</Project>");
			return text.ToString();
		}

		/// <summary>The -getItem JSON's ODReferencePath items grouped by ODProject, or null if absent.</summary>
		public static Dictionary<string, List<string>> ParseLabelledReferencePaths(string stdout)
			=> ParseLabelledItems(stdout, "ODReferencePath");

		/// <summary>The -getItem JSON's <paramref name="itemName"/> items grouped by ODProject, or null if absent.</summary>
		public static Dictionary<string, List<string>> ParseLabelledItems(string stdout, string itemName)
		{
			int start = stdout.IndexOf('{');
			if (start < 0)
				return null;
			try {
				using var document = System.Text.Json.JsonDocument.Parse(stdout.Substring(start));
				if (!document.RootElement.TryGetProperty("Items", out var itemsElement)
				    || !itemsElement.TryGetProperty(itemName, out var list))
					return null;
				var grouped = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
				foreach (var item in list.EnumerateArray()) {
					if (!item.TryGetProperty("Identity", out var identity) || !item.TryGetProperty("ODProject", out var owner))
						continue;
					var key = owner.GetString();
					if (!grouped.TryGetValue(key, out var paths))
						grouped[key] = paths = new List<string>();
					paths.Add(identity.GetString());
				}
				return grouped;
			} catch (System.Text.Json.JsonException) {
				return null;
			}
		}

	}
}
