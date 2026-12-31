// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.Build.Construction;
using NuGet.Versioning;

namespace ICSharpCode.PackageManagement
{
	/// <summary>Applies one validated consolidate candidate atomically across its participating SDK projects.</summary>
	static class PackageConsolidationService
	{
		public static void Apply(IPackageManagementSolution solution, PackageConsolidationRow consolidation)
		{
			if (!NuGetVersion.TryParse(consolidation.CandidateVersion, out _)) throw new InvalidOperationException("The candidate is not a fixed NuGet version.");
			// Apply runs on the operation gate's pool thread, but the project model may only be read on the UI
			// thread: resolve the projects, validate each one and capture the whole rollback set there, before
			// the transaction opens.
			var referencedFiles = new HashSet<string>(consolidation.References.Select(row => row.ProjectFile), StringComparer.OrdinalIgnoreCase);
			(MSBuildBasedProject[] projects, HashSet<string> files) = UiThread.Invoke(() => {
				var openProjects = solution.GetMSBuildProjects().OfType<MSBuildBasedProject>()
					.Where(project => referencedFiles.Contains(project.FileName.ToString())).ToArray();
				if (openProjects.Length != referencedFiles.Count) throw new InvalidOperationException("One or more projects in the consolidation preview are no longer open. Refresh the Dependencies tab before applying it.");
				foreach (MSBuildBasedProject project in openProjects) EnsureSingleUnconditionalReference(project, consolidation.Id);

				var touched = new HashSet<string>(openProjects.Select(project => project.FileName.ToString()), StringComparer.OrdinalIgnoreCase);
				foreach (MSBuildBasedProject project in openProjects) {
					if (string.Equals(project.GetEvaluatedProperty("ManagePackageVersionsCentrally"), "true", StringComparison.OrdinalIgnoreCase)) {
						string props = project.GetEvaluatedProperty("DirectoryPackagesPropsPath");
						if (!string.IsNullOrEmpty(props) && File.Exists(props)) touched.Add(props);
					}
				}
				return (openProjects, touched);
			});

			bool completed = false;
			System.Threading.CancellationToken cancelled = PackageOperationProgress.Cancellation;
			// Unlike the other operations this one is about equal versions: all projects get the new one, or none.
			string setBack = " " + PackageManagementText.Format("Result.SetBack", "Set back: {0}.", string.Join(", ", projects.Select(project => project.Name)));
			void ThrowIfCancelled()
			{
				if (cancelled.IsCancellationRequested)
					throw new OperationCanceledException(PackageManagementText.Get("Result.Cancelled", "Cancelled.") + setBack);
			}
			var restored = new List<MSBuildBasedProject>();
			try {
				using (var transaction = new PackageConsolidationFileTransaction(files)) {
					PackageOperationProgress.Expect(projects.Length);
					foreach (MSBuildBasedProject project in projects) {
						ThrowIfCancelled();
						PackageOperationProgress.Change(PackageChange.Update, consolidation.Id, consolidation.CandidateVersion, project.Name);
						new SdkStylePackageReferenceService(project).AddPackageReference(consolidation.Id, consolidation.CandidateVersion);
					}
					foreach (MSBuildBasedProject project in projects) {
						ThrowIfCancelled();
						restored.Add(project);
						string restoreError = new SdkStylePackageReferenceService(project).Restore(null, cancelled);
						if (restoreError != null) {
							ThrowIfCancelled();
							throw new InvalidOperationException(PackageManagementText.Format("Result.RestoreFailed", "Restore failed for {0}: {1}.", project.Name, restoreError.TrimEnd('.', ' ')) + setBack);
						}
					}
					PackageOperationGate.EndCancellation(cancelled);
					transaction.Commit();
				}
				completed = true;
				foreach (MSBuildBasedProject project in projects) new SdkStylePackageReferenceService(project).RefreshLanguageServices();
			} finally {
				if (!completed) {
					PackageOperationGate.EndCancellation(cancelled);
					UiThread.Invoke(() => {
						foreach (MSBuildBasedProject project in projects) project.ReloadFromDisk();
					});
					// What the restore wrote beside the projects has to fit the old versions again.
					foreach (MSBuildBasedProject project in restored) new SdkStylePackageReferenceService(project).Restore(null);
				}
			}
		}

		static void EnsureSingleUnconditionalReference(MSBuildBasedProject project, string packageId)
		{
			ProjectItemElement[] references = project.MSBuildProjectFile.Items
				.Where(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase)
					&& string.Equals(item.Include, packageId, StringComparison.OrdinalIgnoreCase)).ToArray();
			if (references.Length != 1
				|| !string.IsNullOrWhiteSpace(references[0].Condition)
				|| !string.IsNullOrWhiteSpace(references[0].Parent?.Condition)) {
				throw new InvalidOperationException("'" + project.Name + "' has conditional or multiple PackageReference entries for '" + packageId + "'. Consolidate requires one unconditional reference per project.");
			}
		}
	}
}
