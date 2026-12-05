using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Workspaces
{
	/// <summary>An immutable copy of the open solution: its file and its projects.</summary>
	public sealed class SolutionSnapshot
	{
		public SolutionSnapshot(string filePath, IReadOnlyList<ProjectSnapshot> projects)
		{
			FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
			Projects = projects ?? throw new ArgumentNullException(nameof(projects));
		}

		public string FilePath { get; }
		public IReadOnlyList<ProjectSnapshot> Projects { get; }
	}

	/// <summary>An immutable copy of one project.</summary>
	public sealed class ProjectSnapshot
	{
		public ProjectSnapshot(string name, string filePath, string language, string assemblyName, IReadOnlyList<ProjectFileSnapshot> files)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
			Language = language ?? string.Empty;
			AssemblyName = assemblyName ?? string.Empty;
			Files = files ?? throw new ArgumentNullException(nameof(files));
		}

		public string Name { get; }
		public string FilePath { get; }

		/// <summary>The project's language, such as "C#"; empty when unknown.</summary>
		public string Language { get; }

		public string AssemblyName { get; }

		/// <summary>The project's file items (Compile, None, Content, ...).</summary>
		public IReadOnlyList<ProjectFileSnapshot> Files { get; }
	}

	/// <summary>One file item of a project: its full path and MSBuild item type.</summary>
	public sealed record ProjectFileSnapshot(string FilePath, string ItemType);

	/// <summary>
	/// The workspaces area: snapshots of the solution and its projects. A snapshot is a copy taken on the IDE's main
	/// thread; it does not change when the solution does.
	/// </summary>
	public sealed class WorkspacesExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal WorkspacesExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>A snapshot of the open solution, or null when no solution is open.</summary>
		public Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetSolutionAsync(cancellationToken);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Workspaces;

	public static class WorkspacesExtensibilityExtensions
	{
		/// <summary>The workspaces area of the IDE API.</summary>
		public static WorkspacesExtensibility Workspaces(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new WorkspacesExtensibility(extensibility);
		}
	}
}
