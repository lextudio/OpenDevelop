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
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using NuGet;

namespace ICSharpCode.PackageManagement
{
	public class UpdatedPackagesViewModel : PackagesViewModel
	{
		PackageManagementSelectedProjects selectedProjects;
		UpdatedPackages updatedPackages;
		// Set when the selected project is an SDK-style one: its updates come from NuGet.Protocol, not the legacy repository.
		IList<IPackage> sdkStyleInstalledPackages;
		IReadOnlyList<NuGet.Frameworks.NuGetFramework> sdkStyleFrameworks;
		// The dialog is open for the whole solution, which has SDK-style projects.
		bool sdkStyleSolution;
		ILogger logger;
		
		public UpdatedPackagesViewModel(
			IPackageManagementSolution solution,
			IPackageManagementEvents packageManagementEvents,
			IRegisteredPackageRepositories registeredPackageRepositories,
			IPackageViewModelFactory packageViewModelFactory,
			ITaskFactory taskFactory)
			: base(
				solution,
				packageManagementEvents,
				registeredPackageRepositories,
				packageViewModelFactory,
				taskFactory)
		{
			this.selectedProjects = new PackageManagementSelectedProjects(solution);
			this.logger = packageViewModelFactory.Logger;
			this.packageManagementEvents = packageViewModelFactory.PackageManagementEvents;
			
			ShowPackageSources = true;
			ShowUpdateAllPackages = true;
			ShowPrerelease = true;

			RegisterEvents();
		}
		
		void RegisterEvents()
		{
			packageManagementEvents.ParentPackageInstalled += PackagesUpdated;
			packageManagementEvents.ParentPackageUninstalled += PackagesUpdated;
			packageManagementEvents.ParentPackagesUpdated += PackagesUpdated;
		}

		protected override void OnDispose()
		{
			packageManagementEvents.ParentPackageInstalled -= PackagesUpdated;
			packageManagementEvents.ParentPackageUninstalled -= PackagesUpdated;
			packageManagementEvents.ParentPackagesUpdated -= PackagesUpdated;
		}
		
		void PackagesUpdated(object sender, EventArgs e)
		{
			ReadPackagesAfterOperation();
		}
		
		protected override void UpdateRepositoryBeforeReadPackagesTaskStarts()
		{
			try {
				IPackageRepository repository = RegisteredPackageRepositories.ActiveRepository;
				sdkStyleSolution = !selectedProjects.HasSingleProjectSelected() && solution.UsesPackageReferences;
				if (sdkStyleSolution)
					return; // read in the background, by GetAllPackages
				IQueryable<IPackage> installedPackages = GetInstalledPackages(repository);
				IPackageManagementProject sdkProject = selectedProjects.HasSingleProjectSelected() ? selectedProjects.GetSingleProjectSelected(repository) : null;
				bool sdkStyle = sdkProject != null && sdkProject.UsesPackageReferences;
				sdkStyleInstalledPackages = sdkStyle ? installedPackages.ToList() : null;
				sdkStyleFrameworks = sdkStyle ? sdkProject.TargetFrameworks : null;
				updatedPackages = new UpdatedPackages(installedPackages, repository, selectedProjects.GetConstraintProvider(repository));
			} catch (Exception ex) {
				errorMessage = ex.Message;
			}
		}
		
		IQueryable<IPackage> GetInstalledPackages(IPackageRepository aggregateRepository)
		{
			return selectedProjects.GetPackages(aggregateRepository);
		}
		
		protected override IQueryable<IPackage> GetAllPackages(string searchCriteria, Action<int, int> progress)
		{
			if (sdkStyleSolution) {
				IReadOnlyList<ProjectPackageVersions> projects = solution.GetPackageReferences();
				return SdkStyleUpdates.Get(
					InstalledSdkPackages.Read(SolutionPackageLists.Oldest(projects), PackagesFolder()), searchCriteria, IncludePrerelease,
					packageId => SolutionPackageLists.FrameworksOf(packageId, projects), progress).AsQueryable();
			}
			if (updatedPackages == null) {
				ThrowSavedException();
			}
			if (sdkStyleInstalledPackages != null) {
				return SdkStyleUpdates.Get(sdkStyleInstalledPackages, searchCriteria, IncludePrerelease, sdkStyleFrameworks, progress).AsQueryable();
			}
			// The base view model owns the search box text. UpdatedPackages applies its
			// own local-package filter before asking the feed for newer versions, so carry
			// that text across instead of silently listing every update.
			updatedPackages.SearchTerms = searchCriteria;
			return GetUpdatedPackages();
		}
		
		void ThrowSavedException()
		{
			throw new ApplicationException(errorMessage);
		}
		
		IQueryable<IPackage> GetUpdatedPackages()
		{
			return updatedPackages.GetUpdatedPackages(IncludePrerelease).AsQueryable();
		}
		
		protected override void TryUpdatingAllPackages()
		{
			List<IPackageFromRepository> packages = GetPackagesFromViewModels().ToList();
			var factory = new UpdatePackagesActionFactory(logger, packageManagementEvents);
			IUpdatePackagesAction action = factory.CreateAction(selectedProjects, packages);
			if (sdkStyleSolution || sdkStyleInstalledPackages != null) {
				// An SDK-style project: edit and restore on a pool thread so the dialog stays responsive.
				IPackageActionRunner runner = ActionRunner;
				Task started = PackageOperationGate.Run(
					() => {
						using (StartUpdateOperation(packages.First())) {
							runner.Run(action);
						}
					},
					ex => {
						packageManagementEvents.OnPackageOperationError(ex);
						PackageViewModelOperationLogger.LogError(logger, ex);
					},
					logger: logger);
				if (started == null) {
					throw new InvalidOperationException("Another package operation is still running. Wait for it to finish.");
				}
				return;
			}
			using (StartUpdateOperation(packages.First())) {
				ActionRunner.Run(action);
			}
		}
		
		IDisposable StartUpdateOperation(IPackageFromRepository package)
		{
			return package.Repository.StartUpdateOperation();
		}
		
		IEnumerable<IPackageFromRepository> GetPackagesFromViewModels()
		{
			return PackageViewModels.Select(viewModel => viewModel.GetPackage() as IPackageFromRepository);
		}
	}
}
