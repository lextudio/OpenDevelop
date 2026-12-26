using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Projects of a solution that no build can build: their file is missing or could not be loaded. Unloaded projects are not
	/// among them; the user left those out.
	/// </summary>
	static class UnavailableProjects
	{
		/// <summary>Why <paramref name="project"/> cannot be built, or null when it can be tried.</summary>
		public static string ReasonOf(IProject project)
		{
			return project switch {
				ErrorProject error => error.Exception.Message,
				MissingProject => ResourceService.GetString("ICSharpCode.SharpDevelop.Commands.ProjectBrowser.ProjectFileNotFound"),
				_ => null
			};
		}

		/// <summary>
		/// Whether these projects make the build fail: the one that was asked for is unavailable, or nothing else is built.
		/// Otherwise the other projects decide.
		/// </summary>
		/// <param name="askedForIsUnavailable">The single project that was asked for cannot be built.</param>
		/// <param name="areUnavailable">For each project of the build, unloaded ones aside, whether it cannot be built.</param>
		public static bool FailBuild(bool askedForIsUnavailable, IReadOnlyCollection<bool> areUnavailable)
			=> askedForIsUnavailable || (areUnavailable.Count > 0 && areUnavailable.All(unavailable => unavailable));
	}
}
