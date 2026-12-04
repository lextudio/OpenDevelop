// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System;
using System.IO;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using Microsoft.Build.Construction;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	sealed class SdkStylePackageReferenceService
	{
		readonly MSBuildBasedProject project;
		readonly IPackageManagementProjectService projectService;
		
		public SdkStylePackageReferenceService(MSBuildBasedProject project)
			: this(project, new PackageManagementProjectService())
		{
		}
		
		public SdkStylePackageReferenceService(
			MSBuildBasedProject project,
			IPackageManagementProjectService projectService)
		{
			this.project = project;
			this.projectService = projectService;
		}
		
		/// <summary>
		/// What the project references, as the legacy package objects the Installed tab shows. Safe from any thread:
		/// the project model is read on the UI thread, the nuspecs in the packages folder on the calling one.
		/// </summary>
		public IList<IPackage> GetInstalledPackages()
		{
			var (references, packagesFolder) = SD.MainThread.InvokeIfRequired(() => (
				SolutionPackages.Collect(new[] { project }),
				GlobalPackagesFolder.ForOpenSolution()));
			return InstalledSdkPackages.Read(references, packagesFolder);
		}

		/// <summary>Moves each package to the given version (a changed <c>Version</c>, <c>VersionOverride</c>, or central <c>PackageVersion</c>) and restores once.</summary>
		public void UpdatePackages(IEnumerable<IPackage> packages, ILogger logger)
		{
			foreach (IPackage package in packages) {
				AddPackageReference(package.Id, package.Version.ToString());
			}
			Restore(logger);
		}

		/// <summary>
		/// Removes the package's <c>PackageReference</c> items, saves the project, refreshes the project browser and
		/// restores. Under Central Package Management the <c>PackageVersion</c> entry stays: other projects may use it.
		/// </summary>
		public void UninstallPackage(string packageId, ILogger logger)
		{
			if (RemovePackageReference(packageId)) {
				Restore(logger);
			}
		}

		/// <summary>Removes every <c>PackageReference</c> to the package from the project, saves it and refreshes the project browser. UI thread. False when there was none.</summary>
		public bool RemovePackageReference(string packageId)
		{
			return UiThread.Invoke(() => RemovePackageReferenceOnUiThread(packageId));
		}

		bool RemovePackageReferenceOnUiThread(string packageId)
		{
			bool removed = false;
			project.PerformUpdateOnProjectFile(() => {
				List<ProjectItemElement> references = project.MSBuildProjectFile.Items
					.Where(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase)
						&& string.Equals(item.Include, packageId, StringComparison.OrdinalIgnoreCase))
					.ToList();
				foreach (ProjectItemElement reference in references) {
					ProjectElementContainer group = reference.Parent;
					group.RemoveChild(reference);
					if (group.Count == 0) {
						group.Parent?.RemoveChild(group);
					}
				}
				removed = references.Count > 0;
			});
			if (removed) {
				projectService.Save(project);
				projectService.RefreshProjectBrowser();
			}
			return removed;
		}

		public bool IsInstalled(string packageId)
		{
			return UiThread.Invoke(() => FindPackageReference(packageId) != null);
		}
		
		public void InstallPackage(IPackage package, IPackageRepository sourceRepository, ILogger logger)
		{
			InstallPackage(package.Id, package.Version.ToString(), logger);
		}

		public void InstallPackage(string packageId, string version, ILogger logger)
		{
			AddPackageReference(packageId, version);
			Restore(logger);
		}

		/// <summary>
		/// Adds (or replaces) the PackageReference, saves the project and refreshes the project
		/// browser. Touches the project model, so it moves itself to the UI thread.
		/// </summary>
		public void AddPackageReference(string packageId, string version)
		{
			// Any thread: the project model belongs to the UI thread, and the operations run on a pool thread.
			UiThread.Invoke(() => {
				AddOrUpdatePackageReference(packageId, version);
				projectService.Save(project);
				projectService.RefreshProjectBrowser();
			});
		}
		
		void AddOrUpdatePackageReference(string packageId, string version)
		{
			// Under Central Package Management NuGet rejects a Version on a PackageReference (NU1008):
			// the version belongs in a PackageVersion item of Directory.Packages.props.
			string centralVersionsFile = FindCentralPackageVersionsFile();
			// VersionOverride is deliberately per-reference under CPM. Updating it must not also alter
			// the central pin, or the visible update would leave this project unchanged while changing
			// every other consumer of the central package.
			// Without Central Package Management NuGet ignores VersionOverride, so only then is the plain Version the
			// effective one and the existing logic applies.
			bool centrallyManaged = string.Equals(project.GetEvaluatedProperty("ManagePackageVersionsCentrally"), "true", StringComparison.OrdinalIgnoreCase);
			bool updatesOverride = centrallyManaged && FindPackageReference(packageId)?.Metadata
				.Any(metadata => string.Equals(metadata.Name, "VersionOverride", StringComparison.OrdinalIgnoreCase)) == true;
			if (centralVersionsFile != null && !updatesOverride) {
				// First, so that a props file that cannot be written (read-only, locked, malformed)
				// fails before the in-memory project is changed and a later save persists a reference
				// without any version. An unused PackageVersion left behind by a later failure is harmless.
				CentralPackageVersionsFile.Set(centralVersionsFile, packageId, version);
			}
			project.PerformUpdateOnProjectFile(() => {
				ProjectItemElement existing = FindPackageReference(packageId);
				if (existing != null) {
					// An update changes the version of the reference that is there, in place: replacing the item
					// would leave an empty ItemGroup behind and drop whatever else the reference carries
					// (PrivateAssets, IncludeAssets, ...).
					ProjectMetadataElement overrideMetadata = existing.Metadata.FirstOrDefault(metadata => string.Equals(metadata.Name, "VersionOverride", StringComparison.OrdinalIgnoreCase));
					ProjectMetadataElement versionMetadata = existing.Metadata.FirstOrDefault(metadata => string.Equals(metadata.Name, "Version", StringComparison.OrdinalIgnoreCase));
					if (updatesOverride && overrideMetadata != null) {
						overrideMetadata.Value = version;
						versionMetadata?.Parent.RemoveChild(versionMetadata); // Version remains invalid under CPM.
						return;
					}
					if (centralVersionsFile != null) {
						versionMetadata?.Parent.RemoveChild(versionMetadata); // a Version here would be NU1008
					} else if (versionMetadata != null) {
						versionMetadata.Value = version;
					} else {
						existing.AddMetadata("Version", version, expressAsAttribute: true);
					}
					return;
				}

				ProjectItemGroupElement itemGroup = FindPackageReferenceItemGroup()
					?? project.MSBuildProjectFile.AddItemGroup();
				ProjectItemElement added = itemGroup.AddItem("PackageReference", packageId);
				if (centralVersionsFile == null) {
					added.AddMetadata("Version", version, expressAsAttribute: true);
				}
			});
		}

		/// <summary>The Directory.Packages.props that holds the versions when the project opts into Central Package Management, otherwise null.</summary>
		string FindCentralPackageVersionsFile()
		{
			if (!string.Equals(project.GetEvaluatedProperty("ManagePackageVersionsCentrally"), "true", StringComparison.OrdinalIgnoreCase)) {
				return null;
			}
			string path = project.GetEvaluatedProperty("DirectoryPackagesPropsPath");
			return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
		}

		ProjectItemElement FindPackageReference(string packageId)
		{
			return project.MSBuildProjectFile.Items
				.FirstOrDefault(item =>
					string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase) &&
					string.Equals(item.Include, packageId, StringComparison.OrdinalIgnoreCase));
		}
		
		ProjectItemGroupElement FindPackageReferenceItemGroup()
		{
			return project.MSBuildProjectFile.ItemGroups
				.FirstOrDefault(group => string.IsNullOrWhiteSpace(group.Condition) &&
					group.Items.Any(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase)));
		}
		
		/// <summary>
		/// Runs <c>dotnet restore</c> for the project and returns when it is done: null on success, otherwise why it
		/// failed (also sent to <paramref name="logger"/> when given). The process runs on a pool thread; when called on
		/// the UI thread the dispatcher keeps pumping meanwhile, so the dialog repaints and stays responsive instead of
		/// freezing for the length of the restore (the dialog's commands are synchronous, so the call itself still
		/// returns only when the restore has finished).
		/// </summary>
		public string Restore(ILogger logger)
		{
			// Resolve this while touching the project model is legal. The actual restore normally runs
			// from a package-operation worker, so it must not rediscover/evaluate a project there.
			DotNetSdkService.SdkChoice sdk = SD.MainThread.InvokeIfRequired(() => DotNetSdkService.ResolveSdkForProject(project));
			System.Windows.Threading.Dispatcher dispatcher = System.Windows.Application.Current?.Dispatcher;
			if (dispatcher == null || !dispatcher.CheckAccess()) {
				return RunRestore(logger, sdk);
			}
			var frame = new System.Windows.Threading.DispatcherFrame();
			System.Threading.Tasks.Task<string> restore = System.Threading.Tasks.Task.Run(() => RunRestore(logger, sdk));
			restore.ContinueWith(_ => frame.Continue = false, System.Threading.Tasks.TaskScheduler.Default);
			if (!restore.IsCompleted) {
				System.Windows.Threading.Dispatcher.PushFrame(frame);
			}
			return restore.GetAwaiter().GetResult();
		}

		string RunRestore(ILogger logger, DotNetSdkService.SdkChoice choice)
		{
			try {
				if (choice?.Sdk == null || string.IsNullOrEmpty(choice.Version)) {
					const string noSdk = "No usable .NET SDK is selected for restore. Select one in Tools > Options > .NET SDK.";
					logger?.Log(MessageLevel.Warning, noSdk);
					return noSdk;
				}
				if (!ICSharpCode.SharpDevelop.WorkspaceTrust.Demand(ICSharpCode.SharpDevelop.TrustCapability.ExecuteBuild))
					return ICSharpCode.SharpDevelop.WorkspaceTrust.DescribeDenial(ICSharpCode.SharpDevelop.TrustCapability.ExecuteBuild);
				ProcessStartInfo startInfo = RestoreStartInfo.Create(choice, project.FileName.ToString());
				// No --source: dotnet restore uses the sources NuGet defines for this project (nuget.config in
				// the solution's directory and above, the user's and the machine's), the ones the dialog lists.
				using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(startInfo)) {
					string output = process.StandardOutput.ReadToEnd();
					string error = process.StandardError.ReadToEnd();
					process.WaitForExit();
					if (!string.IsNullOrWhiteSpace(output)) {
						logger?.Log(MessageLevel.Info, output);
					}
					if (process.ExitCode != 0) {
						logger?.Log(MessageLevel.Warning, error);
						return DescribeRestoreFailure(process.ExitCode, error, output);
					}
				}
				return null;
			} catch (Exception ex) {
				logger?.Log(MessageLevel.Warning, "Unable to restore packages after installing '{0}': {1}", project.Name, ex.Message);
				return ex.Message;
			}
		}

		/// <summary>dotnet restore reports problems on stdout as often as on stderr; prefer an error line.</summary>
		static string DescribeRestoreFailure(int exitCode, string error, string output)
		{
			string text = string.IsNullOrWhiteSpace(error) ? output : error;
			string line = (text ?? string.Empty)
				.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))
				?? (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
			return "dotnet restore exited with code " + exitCode + (string.IsNullOrEmpty(line) ? "" : ": " + line);
		}
	}
}
