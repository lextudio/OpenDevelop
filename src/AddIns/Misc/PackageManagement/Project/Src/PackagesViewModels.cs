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
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.PackageManagement
{
	public class PackagesViewModels : IDisposable
	{
		protected PackagesViewModels()
		{
		}
		
		public PackagesViewModels(
			IPackageManagementSolution solution,
			IRegisteredPackageRepositories registeredPackageRepositories,
			IThreadSafePackageManagementEvents packageManagementEvents,
			IPackageActionRunner actionRunner,
			ITaskFactory taskFactory)
		{
			var packageViewModelFactory = new PackageViewModelFactory(solution, packageManagementEvents, actionRunner);
			var updatedPackageViewModelFactory = new UpdatedPackageViewModelFactory(packageViewModelFactory);
			
			AvailablePackagesViewModel = new AvailablePackagesViewModel(solution, packageManagementEvents, registeredPackageRepositories, packageViewModelFactory, taskFactory);
			InstalledPackagesViewModel = new InstalledPackagesViewModel(solution, packageManagementEvents, registeredPackageRepositories, packageViewModelFactory, taskFactory);
			UpdatedPackagesViewModel = new UpdatedPackagesViewModel(solution, packageManagementEvents, registeredPackageRepositories, updatedPackageViewModelFactory, taskFactory);
			RecentPackagesViewModel = new RecentPackagesViewModel(solution, packageManagementEvents, registeredPackageRepositories, packageViewModelFactory, taskFactory);
			ResolvedDependenciesViewModel = new ResolvedDependenciesViewModel(solution, new PackageManagementLogger(packageManagementEvents));

			AvailablePackagesViewModel.PackageSourceSelected += (sender, e) => UpdatedPackagesViewModel.ReadPackagesFromSelectedSource();
			UpdatedPackagesViewModel.PackageSourceSelected += (sender, e) => AvailablePackagesViewModel.ReadPackagesFromSelectedSource();
			projectReloaded = MessageBus<ProjectReloadedMessageEventArgs>.Subscribe(ProjectReloaded);
		}

		readonly IDisposable projectReloaded;

		/// <summary>A project file was changed outside of the IDE while the lists are open.</summary>
		void ProjectReloaded(object sender, ProjectReloadedMessageEventArgs e)
		{
			InstalledPackagesViewModel.ReadPackagesAfterOperation();
			UpdatedPackagesViewModel.ReadPackagesAfterOperation();
		}
		
		public AvailablePackagesViewModel AvailablePackagesViewModel { get; protected set; }
		public InstalledPackagesViewModel InstalledPackagesViewModel { get; protected set; }
		public RecentPackagesViewModel RecentPackagesViewModel { get; protected set; }
		public UpdatedPackagesViewModel UpdatedPackagesViewModel { get; protected set; }
		public ResolvedDependenciesViewModel ResolvedDependenciesViewModel { get; protected set; }
		
		public void ReadPackages()
		{
			AvailablePackagesViewModel.ReadPackages();
			InstalledPackagesViewModel.ReadPackages();
			UpdatedPackagesViewModel.ReadPackages();
			RecentPackagesViewModel.ReadPackages();
			ResolvedDependenciesViewModel.ReadDependencies();
		}
		
		public void Dispose()
		{
			projectReloaded?.Dispose();
			AvailablePackagesViewModel.Dispose();
			InstalledPackagesViewModel.Dispose();
			RecentPackagesViewModel.Dispose();
			UpdatedPackagesViewModel.Dispose();
			ResolvedDependenciesViewModel.Dispose();
		}
	}
}
