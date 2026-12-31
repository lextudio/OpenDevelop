// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// The open projects whose packages are being restored for the first time. Until the language service has their references
	/// nearly every name in their files is unknown, so an editor shows no errors for these files yet.
	/// </summary>
	public static class UnrestoredProjects
	{
		static readonly List<HashSet<string>> waiting = new();

		/// <summary>Whether the errors of this project's files are still to be held back.</summary>
		public static bool Contains(string? projectFileName)
		{
			lock (waiting)
				return projectFileName != null && waiting.Any(projects => projects.Contains(projectFileName));
		}

		/// <summary>
		/// Holds the projects back until their restore has ended, successful or not, and what it brought has reached the language service.
		/// </summary>
		/// <param name="projectFileNames">The projects without restored packages.</param>
		/// <param name="lastPush">The last update of the language service that is under way.</param>
		/// <param name="restore">Completes when no restore is running or queued.</param>
		/// <returns>Whether the projects were held back until the end; false when the solution was closed meanwhile.</returns>
		internal static async Task<bool> WaitAsync(IEnumerable<string> projectFileNames, Func<Task> lastPush, Func<Task> restore)
		{
			var projects = new HashSet<string>(projectFileNames, StringComparer.OrdinalIgnoreCase);
			lock (waiting)
				waiting.Add(projects);
			try {
				await lastPush(); // The restore is queued by then, whoever hears first of the project.
				await restore();
				await lastPush(); // The restore reloaded the projects, and that sent them again.
			} catch (Exception ex) {
				LoggingService.Warn("Waiting for the first restore failed: " + ex.Message);
			}
			lock (waiting)
				return waiting.Remove(projects);
		}

		/// <summary>The solution was closed.</summary>
		internal static void Clear()
		{
			lock (waiting)
				waiting.Clear();
		}
	}
}
