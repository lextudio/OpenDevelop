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
using ICSharpCode.SharpDevelop.NuGet;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using ICSharpCode.PackageManagement;
using NuGet;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	public class PackageViewModel : ViewModelBase<PackageViewModel>
	{
		DelegateCommand addPackageCommand;
		DelegateCommand removePackageCommand;
		DelegateCommand managePackageCommand;
		
		PackageManagementSelectedProjects selectedProjects;
		IPackageManagementEvents packageManagementEvents;
		IPackageFromRepository package;
		IEnumerable<PackageOperation> packageOperations = new PackageOperation[0];
		PackageViewModelOperationLogger logger;
		readonly IPackageActionRunner actionRunner;
		IPackageViewModelParent parent;
		bool packageIsChanging;
		
		public PackageViewModel(
			IPackageViewModelParent parent,
			IPackageFromRepository package,
			PackageManagementSelectedProjects selectedProjects,
			IPackageManagementEvents packageManagementEvents,
			IPackageActionRunner actionRunner,
			ILogger logger)
		{
			this.parent = parent;
			this.package = package;
			this.selectedProjects = selectedProjects;
			this.packageManagementEvents = packageManagementEvents;
			this.actionRunner = actionRunner;
			this.logger = CreateLogger(logger);
			
			CreateCommands();
		}
		
		public IPackageViewModelParent GetParent()
		{
			return parent;
		}
		
		protected virtual PackageViewModelOperationLogger CreateLogger(ILogger logger)
		{
			return new PackageViewModelOperationLogger(logger, package);
		}
		
		void CreateCommands()
		{
			// Not while another operation runs: an SDK-style project's operations are asynchronous (see PackageOperationGate).
			Predicate<object> notBusy = param => !PackageOperationGate.IsBusy;
			addPackageCommand = new DelegateCommand(param => AddOrManagePackage(), notBusy);
			removePackageCommand = new DelegateCommand(param => RemoveOrManagePackage(), notBusy);
			managePackageCommand = new DelegateCommand(param => ManagePackage(), notBusy);
		}
	
		public ICommand AddPackageCommand {
			get { return addPackageCommand; }
		}
		
		public ICommand RemovePackageCommand {
			get { return removePackageCommand; }
		}
		
		public ICommand ManagePackageCommand {
			get { return managePackageCommand; }
		}
		
		public IPackage GetPackage()
		{
			return package;
		}
		
		public bool HasLicenseUrl {
			get { return LicenseUrl != null; }
		}
		
		public Uri LicenseUrl {
			get { return package.LicenseUrl; }
		}
		
		public bool HasProjectUrl {
			get { return ProjectUrl != null; }
		}
		
		public Uri ProjectUrl {
			get { return package.ProjectUrl; }
		}
		
		public bool HasReportAbuseUrl {
			get { return ReportAbuseUrl != null; }
		}
		
		public Uri ReportAbuseUrl {
			get { return package.ReportAbuseUrl; }
		}
		
		// Deprecation and known vulnerabilities of THIS version, asked of the package's feed (NuGet.Protocol's
		// metadata resource). Loaded the first time the details pane binds to HealthText, that is for the
		// selected package only, so browsing a long list costs no extra request per row.
		string healthText = string.Empty;
		bool healthRequested;

		public string HealthText {
			get {
				EnsureHealthRequested();
				return healthText;
			}
		}

		public bool HasHealthWarning {
			get { return healthText.Length > 0; }
		}

		// The projects that use the package, for the details pane when the dialog is open for the solution. Read in the
		// background, like the health, the first time the pane binds to it.
		IReadOnlyList<KeyValuePair<string, string>> projectVersions = Array.Empty<KeyValuePair<string, string>>();
		bool projectVersionsRequested;

		/// <summary>The name of each project that uses the package, with the version it uses.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> ProjectVersions {
			get {
				if (!projectVersionsRequested) {
					projectVersionsRequested = true;
					_ = LoadProjectVersionsAsync();
				}
				return projectVersions;
			}
		}

		public bool HasProjectVersions {
			get { return projectVersions.Count > 0; }
		}

		async Task LoadProjectVersionsAsync()
		{
			if (selectedProjects.HasSingleProjectSelected() || !selectedProjects.Solution.UsesPackageReferences)
				return;
			try {
				projectVersions = await Task.Run(() => selectedProjects.Solution.GetPackageReferences()
					.Where(project => project.Packages.ContainsKey(package.Id))
					.Select(project => KeyValuePair.Create(project.ProjectName, project.Packages[package.Id]))
					.ToList());
				OnPropertyChanged(model => model.ProjectVersions);
				OnPropertyChanged(model => model.HasProjectVersions);
			} catch (Exception ex) {
				AddInLog.Log.Debug("Could not read which projects use " + package.Id + ": " + ex.Message);
			}
		}

		void EnsureHealthRequested()
		{
			if (healthRequested)
				return;
			healthRequested = true;
			_ = LoadHealthAsync();
		}

		async Task LoadHealthAsync()
		{
			try {
				var sources = PackageFeeds.Current();
				var mapping = PackageFeeds.CurrentMapping().Mapping;
				sources = PackageFeeds.ApplyMapping(sources, mapping, package.Id);
				// This runs on the UI thread (a binding asked for HealthText), and the continuation returns to it.
				NuGetPackageHealth health = await NuGetPackageHealthService.GetAsync(sources, package.Id, package.Version.ToString());
				healthText = health.Describe();
				OnPropertyChanged(model => model.HealthText);
				OnPropertyChanged(model => model.HasHealthWarning);
			} catch (Exception ex) {
				AddInLog.Log.Debug("Package health lookup failed for " + package.Id + ": " + ex.Message);
			}
		}

		public bool IsAdded {
			get {
				if (selectedProjects.HasSingleProjectSelected()) {
					return selectedProjects.GetSingleProjectSelected(package.Repository).IsPackageInstalled(package) ||
						(IsPackageInstalled() && !IsProjectPackage(package));
				}
				if (selectedProjects.Solution.UsesPackageReferences) {
					return selectedProjects.Solution.IsPackageReferenced(package.Id);
				}
				return IsPackageInstalled();
			}
		}
		
		/// <summary>
		/// True for a row that offers a newer version of a package the selected project references: it has an Update button
		/// beside Remove. <see cref="IsAdded"/> cannot tell, as it goes by the package's id in an SDK-style project.
		/// </summary>
		public virtual bool IsUpdateAvailable {
			get { return false; }
		}

		protected bool IsPackageInstalled()
		{
			return IsPackageInstalled(package);
		}
		
		public IEnumerable<PackageDependencyGroup> Dependencies {
			get { return PackageDependencyGroup.Create(package.DependencySets); }
		}
		
		public bool HasDependencies {
			get { return package.HasDependencies; }
		}
		
		public bool HasNoDependencies {
			get { return !HasDependencies; }
		}
		
		public IEnumerable<string> Authors {
			get { return package.Authors; }
		}
		
		public bool HasDownloadCount {
			get { return DownloadCount >= 0; }
		}
		
		public string Id {
			get { return package.Id; }
		}
		
		public string Name {
			get { return package.GetName(); }
		}
		
		public bool HasGalleryUrl {
			get { return GalleryUrl != null; }
		}
		
		public bool HasNoGalleryUrl {
			get { return !HasGalleryUrl; }
		}
		
		public Uri GalleryUrl {
			get { return package.GalleryUrl; }
		}
		
		public Uri IconUrl {
			get { return package.IconUrl; }
		}
		
		public string Summary {
			get { return package.SummaryOrDescription(); }
		}
		
		public SemanticVersion Version {
			get { return package.Version; }
		}
		
		public long DownloadCount {
			get { return package.GetTotalDownloadCount(); }
		}
		
		public string Description {
			get { return package.Description; }
		}
		
		public DateTimeOffset? LastPublished {
			get { return package.Published; }
		}
		
		public bool HasLastPublished {
			get { return package.Published.HasValue; }
		}
		
		protected virtual bool IsProjectPackage(IPackage package)
		{
			// A PackageReference project has no solution-level packages: whatever the package contains, it belongs to
			// the project. (The metadata-only packages of the NuGet.Protocol engine list no files, which this check
			// would read as "solution package" and send an uninstall to the solution instead of the project.)
			bool usesPackageReferences = selectedProjects.HasSingleProjectSelected()
				? selectedProjects.GetSingleProjectSelected(this.package.Repository).UsesPackageReferences
				: selectedProjects.Solution.UsesPackageReferences;
			if (usesPackageReferences) {
				return true;
			}
			return package.IsProjectPackage();
		}
		
		public void PackageChanged()
		{
			if (packageIsChanging)
				return;
 			
			packageIsChanging = true;
			
			OnPropertyChanged(model => model.IsManaged);
			OnPropertyChanged(model => model.IsAdded);
			OnPropertyChanged(model => model.IsUpdateAvailable);
			projectVersionsRequested = false; // the details pane asks again when it shows the package
			OnPropertyChanged(model => model.ProjectVersions);
			
			packageIsChanging = false;
		}

		public void AddOrManagePackage()
		{
			try {
				if (!selectedProjects.HasSingleProjectSelected()) {
					if (IsProjectPackage(package)) {
						ManagePackage();
					} else {
						AddPackage();
					}
				} else {
					AddPackage();
				}
			} catch (Exception ex) {
				ReportError(ex);
				logger.LogError(ex);
			}
		}
		
		public void AddPackage()
		{
			ClearReportedMessages();
			logger.LogAddingPackage();
			
			IDisposable operation = StartInstallOperation(package);
			TryAddingPackage();
			FinishOperation(operation);
		}

		/// <summary>Set by <see cref="RunAction"/> when the action was started in the background.</summary>
		Task backgroundOperation;

		/// <summary>
		/// Runs the action. For an SDK-style project that happens on a pool thread (the dialog stays responsive while the
		/// project is edited and restored); anything else runs inline.
		/// </summary>
		void RunAction(IPackageManagementProject project, ProcessPackageAction action)
		{
			Run(project.UsesPackageReferences, () => RunAndReport(action));
		}

		void RunAndReport(ProcessPackageAction action)
		{
			PackageChange change = action is UninstallPackageAction ? PackageChange.Remove
				: action is UpdatePackageAction ? PackageChange.Update : PackageChange.Install;
			PackageOperationProgress.Change(change, action.Package.Id, action.Package.Version?.ToString(), action.Project.Name);
			actionRunner.Run(action);
		}

		void Run(bool inBackground, Action run)
		{
			if (!inBackground) {
				run();
				return;
			}
			backgroundOperation = PackageOperationGate.Run(
				() => {
					try {
						run();
					} catch {
						// Some projects may be changed, others set back: the lists have to show what the files say.
						packageManagementEvents.OnParentPackagesUpdated(new[] { package });
						throw;
					}
				},
				ex => {
					ReportError(ex);
					logger.LogError(ex);
				},
				logger: logger);
			if (backgroundOperation == null) {
				throw new InvalidOperationException("Another package operation is still running. Wait for it to finish.");
			}
		}

		void FinishOperation(IDisposable operation)
		{
			Task pending = backgroundOperation;
			backgroundOperation = null;
			if (pending == null) {
				operation?.Dispose();
				logger.LogAfterPackageOperationCompletes();
				return;
			}
			// The operation is still running: its end is reported from the UI thread once it has finished.
			pending.ContinueWith(
				_ => UiThread.Post(() => {
					operation?.Dispose();
					logger.LogAfterPackageOperationCompletes();
				}),
				TaskScheduler.Default);
		}
		
		void TryAddingPackage()
		{
			try {
				if (selectedProjects.HasSingleProjectSelected() || IsProjectPackage(package)) {
					GetInstallOperationsForProject();
					if (LicensesAccepted()) {
						InstallPackageIntoProject();
					}
				} else {
					InstallPackageIntoSolution();
				}
			} catch (Exception ex) {
			 	ReportError(ex);
				logger.LogError(ex);
			}
		}
		
		protected virtual IDisposable StartInstallOperation(IPackageFromRepository package)
		{
			return package.StartInstallOperation();
		}
		
		void ClearReportedMessages()
		{
			packageManagementEvents.OnPackageOperationsStarting();
		}
		
		void GetInstallOperationsForProject()
		{
			IPackageManagementProject project = GetSingleProjectSelected();
			project.Logger = logger;
			InstallPackageAction installAction = project.CreateInstallPackageAction();
			installAction.AllowPrereleaseVersions = parent.IncludePrerelease;
			packageOperations = project.GetInstallPackageOperations(package, installAction);
		}
		
		void GetInstallOperationsForSelectedProjects(IEnumerable<IPackageManagementSelectedProject> projects)
		{
			packageOperations = new PackageOperation[0];
			
			IPackageManagementSelectedProject firstSelectedProject = projects.FirstOrDefault(project => project.IsSelected && project.IsEnabled);
			
			if (firstSelectedProject != null) {
				InstallPackageAction installAction = firstSelectedProject.Project.CreateInstallPackageAction();
				installAction.AllowPrereleaseVersions = parent.IncludePrerelease;
				packageOperations = firstSelectedProject.Project.GetInstallPackageOperations(package, installAction);
			}
		}
		
		IPackageManagementProject GetSingleProjectSelected()
		{
			return selectedProjects.GetSingleProjectSelected(package.Repository);
		}
		
		IEnumerable<IPackage> GetPackagesRequiringLicenseAcceptance()
		{
			IList<IPackage> packagesToBeInstalled = GetPackagesToBeInstalled();
			return GetPackagesRequiringLicenseAcceptance(packagesToBeInstalled);
		}
		
		IEnumerable<IPackage> GetPackagesRequiringLicenseAcceptance(IEnumerable<IPackage> packagesToBeInstalled)
		{
			return packagesToBeInstalled.Where(PackageRequiresLicenseAcceptance);
		}
		
		IList<IPackage> GetPackagesToBeInstalled()
		{
			var packages = new List<IPackage>();
			foreach (PackageOperation operation in packageOperations) {
				if (operation.Action == PackageAction.Install) {
					packages.Add(operation.Package);
				}
			}
			return packages;
		}

		bool PackageRequiresLicenseAcceptance(IPackage packageToCheck)
		{
			return packageToCheck.RequireLicenseAcceptance && !IsPackageInstalled(packageToCheck);
		}
		
		bool IsPackageInstalled(IPackage packageToCheck)
		{
			return selectedProjects.Solution.IsPackageInstalled(packageToCheck);
		}

		protected virtual void InstallPackageIntoSolution()
		{
			ISolutionPackageRepository solutionRepository = selectedProjects.Solution.CreateSolutionPackageRepository();
			var installAction = new InstallPackageAction(null, packageManagementEvents);
			installAction.Package = package;
			installAction.IgnoreDependencies = false;
			installAction.AllowPrereleaseVersions = parent.IncludePrerelease;
			
			GetInstallOperationsForSolutionPackage(solutionRepository, installAction, package);
			
			if (LicensesAccepted()) {
				InstallPackageIntoSolution(solutionRepository, installAction, package);
				packageManagementEvents.OnParentPackageInstalled(package);
			}
		}

		void GetInstallOperationsForSolutionPackage(
			ISolutionPackageRepository solutionRepository, 
			InstallPackageAction installAction,
			IPackageFromRepository installPackage)
		{
			var resolverFactory = new PackageOperationsResolverFactory();
			var resolver = resolverFactory.CreateInstallPackageOperationResolver(
				solutionRepository.Repository, 
				installPackage.Repository, 
				logger, 
				installAction);
			packageOperations = resolver.ResolveOperations(installPackage);
		}

		void InstallPackageIntoSolution(
			ISolutionPackageRepository solutionRepository, 
			InstallPackageAction installAction,
			IPackageFromRepository installPackage)
		{
			var packageManager = new PackageManager(
				installPackage.Repository, 
				solutionRepository.PackagePathResolver, 
				solutionRepository.FileSystem, 
				solutionRepository.Repository);
			
			packageManager.InstallPackage(
				installPackage.Id, 
				installPackage.Version, 
				installAction.IgnoreDependencies, 
				installAction.AllowPrereleaseVersions);
		}
		
		protected void UpdatePackageInSolution()
		{
			ISolutionPackageRepository solutionRepository = selectedProjects.Solution.CreateSolutionPackageRepository();
			var updateAction = new UpdatePackageAction(null, packageManagementEvents);
			updateAction.Package = package;
			updateAction.AllowPrereleaseVersions = parent.IncludePrerelease;
			
			GetUpdateOperationsForSolutionPackage(solutionRepository, updateAction, package);
			
			if (LicensesAccepted()) {
				UpdateSolutionLevelPackage(solutionRepository, updateAction, package);
				
				IEnumerable<IPackage> updatedPackages = packageOperations
					.Where(packageOperation => packageOperation.Package != null)
					.Select(packageOperation => packageOperation.Package)
					.Distinct();
				
				packageManagementEvents.OnParentPackagesUpdated(updatedPackages);
			}
		}

		void GetUpdateOperationsForSolutionPackage(
			ISolutionPackageRepository solutionRepository, 
			UpdatePackageAction updateAction,
			IPackageFromRepository updatePackage)
		{
			var resolverFactory = new PackageOperationsResolverFactory();
			var resolver = resolverFactory.CreateUpdatePackageOperationResolver(
				solutionRepository.Repository, 
				updatePackage.Repository, 
				logger, 
				updateAction);
			packageOperations = resolver.ResolveOperations(updatePackage);
		}

		void UpdateSolutionLevelPackage(
			ISolutionPackageRepository solutionRepository, 
			UpdatePackageAction updateAction,
			IPackageFromRepository updatePackage)
		{
			var packageManager = new PackageManager(
				updatePackage.Repository, 
				solutionRepository.PackagePathResolver, 
				solutionRepository.FileSystem, 
				solutionRepository.Repository);
			
			packageManager.UpdatePackage(
				updatePackage.Id, 
				updateAction.UpdateDependencies, 
				updateAction.AllowPrereleaseVersions);
		}
		
		void InstallPackageIntoProject()
		{
			InstallPackageIntoProject(packageOperations);
		}
		
		void InstallPackageIntoProject(IEnumerable<PackageOperation> installOperations)
		{
			IPackageManagementProject project = GetSingleProjectSelected();
			ProcessPackageOperationsAction action = CreateInstallPackageAction(project);
			action.AllowPrereleaseVersions = parent.IncludePrerelease;
			action.Package = package;
			action.Operations = installOperations;
			RunAction(project, action);
		}
		
		protected virtual ProcessPackageOperationsAction CreateInstallPackageAction(
			IPackageManagementProject project)
		{
			return project.CreateInstallPackageAction();
		}
		
		void ReportError(Exception ex)
		{
			packageManagementEvents.OnPackageOperationError(ex);
		}
		 
		public void RemoveOrManagePackage()
		{
			try {
				if (selectedProjects.HasMultipleProjects()) {
					if (IsProjectPackage(package)) {
						ManagePackage();
					} else {
						RemovePackage();
					}
				} else {
					RemovePackage();
				}
			} catch (Exception ex) {
				ReportError(ex);
				logger.LogError(ex);
			}
		}
		
		public void RemovePackage()
		{
			ClearReportedMessages();
			logger.LogRemovingPackage(GetInstalledPackage());
			
			TryRemovingPackage();
			
			FinishOperation(null);
		}
		
		/// <summary>The package as it is installed, for the message of a removal: a row of the Updates tab has the newer version.</summary>
		protected virtual IPackage GetInstalledPackage()
		{
			return package;
		}

		void TryRemovingPackage()
		{
			try {
				if (IsProjectPackage(package)) {
					IPackageManagementProject project = GetSingleProjectSelected();
					UninstallPackageAction action = project.CreateUninstallPackageAction();
					action.Package = package;
					RunAction(project, action);
				} else {
					UninstallPackageFromSolution();
				}
			} catch (Exception ex) {
				ReportError(ex);
				logger.LogError(ex);
			}
		}
		

		void UninstallPackageFromSolution()
		{
			var solutionPackageRepository = PackageManagementServices.Solution.CreateSolutionPackageRepository();
			var packageManager = new PackageManager(
				solutionPackageRepository.Repository, 
				solutionPackageRepository.PackagePathResolver, 
				solutionPackageRepository.FileSystem);
			
			packageManager.UninstallPackage(package);
			
			solutionPackageRepository.Repository.RemovePackage(package);
			
			packageManagementEvents.OnParentPackageUninstalled(package);
		}
		
		public bool IsManaged {
			get {
				if (selectedProjects.HasSingleProjectSelected()) {
					// Single Project selected 
					// Project-level Package Management
					return false; // [Add]/[Remove]
				}
				// Solution selected 
				// Project-level/Solution-level Package Management
				if (IsAdded) {
					if (IsProjectPackage(package)) {
						return true; // [Manage] Button
					}
					return false; // [Remove] Button
				}
				// package.IsProjectPackage() is too slow on uninstalled packages
				// check ([Add] or [Manage]) after user press on [Add] Package Button
				return false; // [Add] Button -> redirect to [Manage] if (package.IsProjectPackage())
			}
		}
		
		public void ManagePackage()
		{
			List<IPackageManagementSelectedProject> projects = GetSelectedProjectsForPackage();
			if (packageManagementEvents.OnSelectProjects(projects)) {
				ManagePackagesForSelectedProjects(projects);
			}
		}
		
		List<IPackageManagementSelectedProject> GetSelectedProjectsForPackage()
		{
			return selectedProjects.GetProjects(package).ToList();
		}
		
		public void ManagePackagesForSelectedProjects(IEnumerable<IPackageManagementSelectedProject> projects)
		{
			ClearReportedMessages();
			logger.LogManagingPackage();
			
			IDisposable operation = StartInstallOperation(package);
			TryManagePackagesForSelectedProjects(projects);
			FinishOperation(operation);
		}
		
		void TryManagePackagesForSelectedProjects(IEnumerable<IPackageManagementSelectedProject> projects)
		{
			try {
				IList<ProcessPackageAction> actions = GetProcessPackageActionsForSelectedProjects(projects);
				// Nobody has to accept a license to remove a package.
				if (IsPackageInstalled() || actions.All(action => action is UninstallPackageAction) || LicensesAccepted(projects)) {
					RunActionsIfAnyExist(actions);
				}
			} catch (Exception ex) {
				ReportError(ex);
				logger.LogError(ex);
			}
		}
		
		protected virtual bool AnyProjectsSelected(IList<IPackageManagementSelectedProject> projects)
		{
			return projects.Any(project => project.IsSelected);
		}
		
		public IList<ProcessPackageAction> GetProcessPackageActionsForSelectedProjects(
			IEnumerable<IPackageManagementSelectedProject> selectedProjects)
		{
			var actions = new List<ProcessPackageAction>();
			foreach (IPackageManagementSelectedProject selectedProject in selectedProjects.Where(project => project.IsEnabled)) {
				ProcessPackageAction action = CreatePackageManageAction(selectedProject);
				if (action != null) {
					actions.Add(action);
				}
			}
			return actions;
		}
		
		protected virtual ProcessPackageAction CreatePackageManageAction(IPackageManagementSelectedProject selectedProject)
		{
			if (selectedProject.IsSelected) {
				return CreateInstallPackageManageActionForSelectedProject(selectedProject);
			}
			return CreateUninstallPackageManageActionForSelectedProject(selectedProject);
		}
		
		ProcessPackageAction CreateInstallPackageManageActionForSelectedProject(IPackageManagementSelectedProject selectedProject)
		{
			if (!selectedProject.Project.IsPackageInstalled(package)) {
				return CreateInstallPackageAction(selectedProject);
			}
			return null;
		}
		
		ProcessPackageAction CreateUninstallPackageManageActionForSelectedProject(IPackageManagementSelectedProject selectedProject)
		{
			if (selectedProject.Project.IsPackageInstalled(package)) {
				return CreateUninstallPackageAction(selectedProject);
			}
			return null;
		}
		
		protected ProcessPackageAction CreateUpdatePackageManageActionForSelectedProject(IPackageManagementSelectedProject selectedProject)
		{
			// Not IsPackageInstalled: an SDK-style project counts the older version as installed too.
			if (selectedProject.Project.HasOlderPackageInstalled(package)) {
				return CreateUpdatePackageAction(selectedProject);
			}
			return null;
		}

		bool LicensesAccepted(IEnumerable<IPackageManagementSelectedProject> projects)
		{
			GetInstallOperationsForSelectedProjects(projects);
			return LicensesAccepted();
		}
		
		bool LicensesAccepted()
		{
			IEnumerable<IPackage> licensedPackages = GetPackagesRequiringLicenseAcceptance();
			if (licensedPackages.Any()) {
				return packageManagementEvents.OnAcceptLicenses(licensedPackages);
			}
			return true;
		}
		
		protected ProcessPackageAction CreateInstallPackageAction(IPackageManagementSelectedProject selectedProject)
		{
			IPackageManagementProject project = selectedProject.Project;
			project.Logger = logger;
			
			ProcessPackageOperationsAction action = CreateInstallPackageAction(project);
			action.AllowPrereleaseVersions = parent.IncludePrerelease;
			action.Package = package;
			return action;
		}
		
		protected ProcessPackageAction CreateUninstallPackageAction(IPackageManagementSelectedProject selectedProject)
		{
			IPackageManagementProject project = selectedProject.Project;
			project.Logger = logger;
			
			ProcessPackageAction action = project.CreateUninstallPackageAction();
			action.Package = package;
			return action;
		}
		
		protected ProcessPackageAction CreateUpdatePackageAction(IPackageManagementSelectedProject selectedProject)
		{
			IPackageManagementProject project = selectedProject.Project;
			project.Logger = logger;
			
			ProcessPackageOperationsAction action = project.CreateUpdatePackageAction();
			action.AllowPrereleaseVersions = parent.IncludePrerelease;
			action.Package = package;
			return action;
		}
		
		void RunActionsIfAnyExist(IList<ProcessPackageAction> actions)
		{
			if (actions.Any()) {
				if (actions.All(action => action.Project.UsesPackageReferences)) {
					Run(true, () => {
						PackageOperationProgress.Expect(actions.Count);
						PackageChangeBatch.Run(actions.Select(action => (action.Project.Name, (Action)(() => RunAndReport(action)))), logger);
					});
				} else {
					actionRunner.Run(actions);
				}
			}
		}
	}
}
