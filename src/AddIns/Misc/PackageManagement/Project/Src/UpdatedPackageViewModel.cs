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
using System.Linq;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	public class UpdatedPackageViewModel : PackageViewModel
	{
		public UpdatedPackageViewModel(
			IPackageViewModelParent parent,
			IPackageFromRepository package,
			SelectedProjectsForUpdatedPackages selectedProjects,
			IPackageManagementEvents packageManagementEvents,
			IPackageActionRunner actionRunner,
			ILogger logger)
			: base(
				parent, 
				package, 
				selectedProjects, 
				packageManagementEvents, 
				actionRunner, 
				logger)
		{
			this.selectedProjects = selectedProjects;
		}
		
		SelectedProjectsForUpdatedPackages selectedProjects;
		
		// Every row of the tab is a newer version, and the tab is read again after each operation.
		public override bool IsUpdateAvailable {
			get {
				IPackageManagementProject project = GetSingleSdkStyleProject();
				return project != null && project.IsPackageInstalled(Id);
			}
		}

		IPackageManagementProject GetSingleSdkStyleProject()
		{
			if (!selectedProjects.HasSingleProjectSelected())
				return null;
			IPackageManagementProject project = selectedProjects.GetSingleProjectSelected(((IPackageFromRepository)GetPackage()).Repository);
			return project.UsesPackageReferences ? project : null;
		}

		protected override IPackage GetInstalledPackage()
		{
			IPackage installed = GetSingleSdkStyleProject()?.GetPackages()
				.FirstOrDefault(package => string.Equals(package.Id, Id, StringComparison.OrdinalIgnoreCase));
			return installed ?? base.GetInstalledPackage();
		}

		protected override void InstallPackageIntoSolution()
		{
			UpdatePackageInSolution();
		}
		
		protected override ProcessPackageAction CreatePackageManageAction(IPackageManagementSelectedProject selectedProject)
		{
			if (selectedProject.IsSelected) {
				return CreateUpdatePackageManageActionForSelectedProject(selectedProject);
			}
			return null;
		}
		
		protected override IDisposable StartInstallOperation(IPackageFromRepository package)
		{
			return package.StartUpdateOperation();
		}
		
		protected override ProcessPackageOperationsAction CreateInstallPackageAction(IPackageManagementProject project)
		{
			return project.CreateUpdatePackageAction();
		}
	}
}
