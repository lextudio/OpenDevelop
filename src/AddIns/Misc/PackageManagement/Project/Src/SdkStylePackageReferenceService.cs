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
using System.Threading;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.NuGet;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using Microsoft.Build.Construction;
using NuGet;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	public sealed class SdkStylePackageReferenceService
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
		public void UpdatePackages(IEnumerable<IPackage> packages, ILogger logger, Action<IPackage> updating = null)
		{
			PackageChangeBatch.Run(project.Name, () => {
				foreach (IPackage package in packages) {
					updating?.Invoke(package);
					AddPackageReference(package.Id, package.Version.ToString());
				}
			}, logger);
		}

		/// <summary>
		/// Removes the package's <c>PackageReference</c> items, saves the project, refreshes the project browser and
		/// restores. Under Central Package Management the <c>PackageVersion</c> entry stays: other projects may use it.
		/// </summary>
		public void UninstallPackage(string packageId, ILogger logger)
		{
			PackageChangeBatch.Run(project.Name, () => RemovePackageReference(packageId), logger);
		}

		/// <summary>Removes every <c>PackageReference</c> to the package from the project, saves it and refreshes the project browser. UI thread. False when there was none.</summary>
		public bool RemovePackageReference(string packageId)
		{
			if (!IsInstalled(packageId))
				return false;
			bool removed = false;
			PackageChangeBatch.Make(project, projectService.RefreshProjectBrowser, packageId, null, () => removed = UiThread.Invoke(() => RemovePackageReferenceOnUiThread(packageId)));
			return removed;
		}

		bool RemovePackageReferenceOnUiThread(string packageId)
		{
			bool removed = ProjectPackageReferences.Remove(project, packageId);
			if (removed) {
				projectService.Save(project);
				projectService.RefreshProjectBrowser();
			}
			return removed;
		}

		/// <summary>The version the project uses, a central one included; null when it does not reference the package.</summary>
		public string GetInstalledVersion(string packageId)
		{
			return UiThread.Invoke(() => SolutionPackages.CollectAll(project)).GetValueOrDefault(packageId);
		}

		public bool IsInstalled(string packageId)
		{
			return UiThread.Invoke(() => ProjectPackageReferences.Find(project, packageId) != null);
		}
		
		public void InstallPackage(IPackage package, IPackageRepository sourceRepository, ILogger logger)
		{
			PackageChangeBatch.Run(project.Name, () => AddPackageReference(package.Id, package.Version.ToString()), logger);
		}

		/// <summary>What a restore of several projects did.</summary>
		internal sealed class RestoreResult
		{
			/// <summary>The projects that are not restored, each with the reason.</summary>
			public readonly List<(MSBuildBasedProject Project, string Reason)> Failures = new();

			/// <summary>Whether a restore ran at all, and may have written something.</summary>
			public bool Started;
		}

		/// <summary>Restores the projects together and refreshes the language services of those that worked. Not on the UI thread.</summary>
		internal static RestoreResult RestoreAll(IReadOnlyList<MSBuildBasedProject> projects, ILogger logger, CancellationToken cancelled)
		{
			var result = new RestoreResult();
			// A page in a browser and an iPad have no folder that a restore of its own shares with the IDE for certain.
			if (projects.Count == 1 || OperatingSystem.IsBrowser() || OperatingSystem.IsIOS()) {
				foreach (MSBuildBasedProject project in projects) {
					var service = new SdkStylePackageReferenceService(project);
					string failure = service.Restore(logger, cancelled, out bool started);
					result.Started |= started;
					if (failure == null)
						service.RefreshLanguageServices();
					else
						result.Failures.Add((project, failure));
				}
				return result;
			}
			var choices = SD.MainThread.InvokeIfRequired(() => projects.Select(project => (Project: project, Sdk: DotNetSdkService.ResolveSdkForProject(project))).ToList());
			PackageOperationProgress.Restoring();
			// The projects of a solution can have different SDKs, through a global.json of their own.
			foreach (var group in choices.GroupBy(choice => (choice.Sdk?.Sdk?.RootPath, choice.Sdk?.Version))) {
				var failed = RestoreStartInfo.RunAll(group.Select(choice => choice.Project.FileName.ToString()).ToList(), logger, group.First().Sdk, PackageOperationProgress.RestoreOutput, cancelled, out bool started, PackageOperationProgress.PackageFetched);
				result.Started |= started;
				foreach (MSBuildBasedProject project in group.Select(choice => choice.Project)) {
					if (failed.TryGetValue(project.FileName.ToString(), out string failure))
						result.Failures.Add((project, failure));
					else
						new SdkStylePackageReferenceService(project).RefreshLanguageServices();
				}
			}
			return result;
		}
		/// <summary>Has the open editors of the project analysed with the packages that a restore has just brought. Does not wait for it.</summary>
		public void RefreshLanguageServices()
		{
			UiThread.Post(async () => {
				try {
					var registry = SD.GetService<LanguageServiceRegistry>();
					if (registry == null)
						return;
					// A project has one service for each of its languages, and refreshing through any of its files reloads the project.
					var files = SD.FileService.OpenedFiles.Select(file => file.FileName)
						.Where(file => file != null && project.IsFileInProject(file))
						.DistinctBy(file => file.GetExtension(), StringComparer.OrdinalIgnoreCase).ToArray();
					foreach (var file in files)
						await registry.RefreshProjectAsync(file.ToString(), System.Threading.CancellationToken.None);
				} catch (Exception ex) {
					AddInLog.Log.Warn("Refreshing the language services of '" + project.Name + "' after a restore failed: " + ex.Message);
				}
			});
		}

		/// <summary>
		/// Adds (or replaces) the PackageReference, saves the project and refreshes the project
		/// browser. Touches the project model, so it moves itself to the UI thread.
		/// </summary>
		public void AddPackageReference(string packageId, string version)
		{
			// An update would move only the first of them, and leave the frameworks at different versions unasked.
			if (UiThread.Invoke(() => SolutionPackages.CountReferences(project, packageId)) > 1)
				throw new InvalidOperationException("'" + project.Name + "' has several PackageReference entries for '" + packageId + "', for example one for each target framework. Change their versions in the project file.");
			// Any thread: the project model belongs to the UI thread, and the operations run on a pool thread.
			PackageChangeBatch.Make(project, projectService.RefreshProjectBrowser, packageId, version, () => UiThread.Invoke(() => {
				ProjectPackageReferences.AddOrUpdate(project, packageId, version);
				projectService.Save(project);
				projectService.RefreshProjectBrowser();
			}));
		}
		
		/// <summary>
		/// Runs <c>dotnet restore</c> for the project and returns when it is done: null on success, otherwise why it
		/// failed (also sent to <paramref name="logger"/> when given). The process runs on a pool thread; when called on
		/// the UI thread the dispatcher keeps pumping meanwhile, so the dialog repaints and stays responsive instead of
		/// freezing for the length of the restore (the dialog's commands are synchronous, so the call itself still
		/// returns only when the restore has finished).
		/// </summary>
		public string Restore(ILogger logger, CancellationToken cancelled = default)
		{
			return Restore(logger, cancelled, out _);
		}

		string Restore(ILogger logger, CancellationToken cancelled, out bool started)
		{
			// Resolve this while touching the project model is legal. The actual restore normally runs
			// from a package-operation worker, so it must not rediscover/evaluate a project there.
			DotNetSdkService.SdkChoice sdk = SD.MainThread.InvokeIfRequired(() => DotNetSdkService.ResolveSdkForProject(project));
			System.Windows.Threading.Dispatcher dispatcher = System.Windows.Application.Current?.Dispatcher;
			if (dispatcher == null || !dispatcher.CheckAccess()) {
				PackageOperationProgress.Restoring();
				return RestoreStartInfo.Run(project.FileName, logger, sdk, PackageOperationProgress.RestoreOutput, cancelled, out started, PackageOperationProgress.PackageFetched);
			}
			started = true;
			var frame = new System.Windows.Threading.DispatcherFrame();
			System.Threading.Tasks.Task<string> restore = System.Threading.Tasks.Task.Run(() => RestoreStartInfo.Run(project.FileName, logger, sdk, null, cancelled, out _));
			restore.ContinueWith(_ => frame.Continue = false, System.Threading.Tasks.TaskScheduler.Default);
			if (!restore.IsCompleted) {
				System.Windows.Threading.Dispatcher.PushFrame(frame);
			}
			return restore.GetAwaiter().GetResult();
		}
	}
}
