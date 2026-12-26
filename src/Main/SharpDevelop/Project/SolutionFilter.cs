using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// A Visual Studio solution filter (.slnf): a JSON file that names the solution to open and the
	/// projects to load. The format is the one Visual Studio and MSBuild use, e.g.
	/// <code>{ "solution": { "path": "Foo.slnx", "projects": [ "src\\A\\A.csproj" ] } }</code>.
	/// The solution path is relative to the filter file; the project paths are relative to the
	/// solution file. Projects the filter does not list are loaded as
	/// <see cref="UnloadedProject"/> placeholders - the same state as user-unloaded projects - so the
	/// solution keeps every entry and configuration while only the filtered subset is evaluated.
	/// </summary>
	sealed class SolutionFilter
	{
		SolutionFilter(FileName filterFileName, FileName solutionFileName, IReadOnlyList<string> projectPaths)
		{
			FilterFileName = filterFileName;
			SolutionFileName = solutionFileName;
			ProjectPaths = projectPaths;
		}

		public FileName FilterFileName { get; }
		public FileName SolutionFileName { get; }
		/// <summary>Project paths relative to the solution file, normalized to forward slashes.</summary>
		public IReadOnlyList<string> ProjectPaths { get; }

		public string Name => FilterFileName.GetFileNameWithoutExtension();

		public bool Includes(FileName projectFile)
		{
			string key = Normalize(FileUtility.GetRelativePath(Path.GetDirectoryName(SolutionFileName.ToString()), projectFile.ToString()));
			foreach (string candidate in ProjectPaths) {
				if (string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return false;
		}

		public static SolutionFilter Load(FileName filterFileName)
		{
			if (filterFileName == null)
				throw new ArgumentNullException("filterFileName");
			if (!File.Exists(filterFileName.ToString()))
				throw new FileNotFoundException("The solution filter file does not exist.", filterFileName.ToString());

			using (var stream = File.OpenRead(filterFileName.ToString())) {
				using (var document = JsonDocument.Parse(stream, new JsonDocumentOptions {
					AllowTrailingCommas = true,
					CommentHandling = JsonCommentHandling.Skip
				})) {
					JsonElement root = document.RootElement;
					JsonElement solution = root.TryGetProperty("solution", out var solutionElement) ? solutionElement : root;
					if (solution.ValueKind != JsonValueKind.Object
					    || !solution.TryGetProperty("path", out var pathElement)
					    || pathElement.ValueKind != JsonValueKind.String
					    || string.IsNullOrWhiteSpace(pathElement.GetString())) {
						throw new InvalidOperationException("'" + filterFileName + "' is not a solution filter: it has no solution.path.");
					}

					string filterDirectory = Path.GetDirectoryName(filterFileName.ToString());
					// VS writes Windows separators even for .slnx filters; on Unix a backslash is not
					// a directory separator, so translate before combining.
					string solutionPath = Path.GetFullPath(Path.Combine(
						filterDirectory,
						pathElement.GetString().Replace('\\', Path.DirectorySeparatorChar)));
					var projects = new List<string>();
					if (solution.TryGetProperty("projects", out var projectsElement) && projectsElement.ValueKind == JsonValueKind.Array) {
						foreach (JsonElement project in projectsElement.EnumerateArray()) {
							if (project.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(project.GetString()))
								projects.Add(Normalize(project.GetString()));
						}
					}
					return new SolutionFilter(filterFileName, new FileName(solutionPath), projects);
				}
			}
		}

		/// <summary>Writes the filter in the Visual Studio format. Pass the project paths relative to
		/// the solution file; the current solution format decides the separator (VS writes backslashes
		/// for .sln and forward slashes for .slnx).</summary>
		public static void Save(FileName filterFileName, FileName solutionFileName, IEnumerable<string> projectPaths, bool useForwardSlashes)
		{
			string relativeSolution = FileUtility.GetRelativePath(
				Path.GetDirectoryName(filterFileName.ToString()),
				solutionFileName.ToString()).Replace('\\', '/');
			if (!useForwardSlashes)
				relativeSolution = relativeSolution.Replace('/', '\\');
			var projects = projectPaths
				.Select(path => useForwardSlashes ? Normalize(path) : Normalize(path).Replace('/', '\\'))
				.ToList();
			var filter = new {
				solution = new {
					path = relativeSolution,
					projects
				}
			};
			string directory = Path.GetDirectoryName(filterFileName.ToString());
			if (!string.IsNullOrEmpty(directory))
				Directory.CreateDirectory(directory);
			File.WriteAllText(filterFileName.ToString(), JsonSerializer.Serialize(filter, new JsonSerializerOptions { WriteIndented = true }));
		}

		/// <summary>The same filter of the solution under its new name, written to its file.</summary>
		public SolutionFilter WithSolution(FileName solutionFileName)
		{
			Save(FilterFileName, solutionFileName, ProjectPaths, solutionFileName.HasExtension(".slnx"));
			return new SolutionFilter(FilterFileName, solutionFileName, ProjectPaths);
		}

		static string Normalize(string path)
		{
			return (path ?? string.Empty).Replace('\\', '/');
		}
	}
}
