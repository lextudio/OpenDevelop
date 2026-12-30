using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.Translations;

public static class TranslationsService
{
	/// <summary>Set at startup: the new API the projects are read through.</summary>
	internal static OpenDevelopExtensibility? Extensibility { get; set; }

	/// <summary>
	/// The open project whose project file is <paramref name="projectFile"/>; for an empty path the solution's first project.
	/// Null when there is none.
	/// </summary>
	public static async Task<ProjectSnapshot?> FindProjectAsync(string projectFile, CancellationToken cancellationToken)
	{
		if (Extensibility == null)
			return null;
		var workspaces = Extensibility.Workspaces();
		if (string.IsNullOrEmpty(projectFile))
			projectFile = (await workspaces.QueryProjectsAsync(projects => projects.Select(p => p.Path), cancellationToken)).FirstOrDefault() ?? "";
		// Only the files of this project are copied, not those of the whole solution.
		return projectFile.Length == 0 ? null : (await workspaces.QueryProjectByPathAsync(projects => projects, projectFile, cancellationToken)).FirstOrDefault();
	}

	/// <summary>Updates the .pot and every .po of <paramref name="project"/>; null when there is no project or it has no folder.</summary>
	public static TranslationProject.UpdateResult? Update(ProjectSnapshot? project)
	{
		var directory = project == null ? null : Path.GetDirectoryName(project.Path);
		if (project == null || string.IsNullOrEmpty(directory)) return null;
		var files = project.Files.Select(file => file.FilePath).Where(File.Exists).ToList();
		return TranslationProject.UpdateProject(project.Name, directory, files, TranslatableStringSources.All);
	}
}
