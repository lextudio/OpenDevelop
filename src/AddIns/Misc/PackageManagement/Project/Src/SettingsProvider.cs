// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using NuGet;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	public class SettingsProvider : ISettingsProvider
	{
		public static Func<string, ISettings> LoadDefaultSettings
			= directory => new PortableNuGetSettings(directory);
		
		IPackageManagementProjectService projectService;
		
		public SettingsProvider()
			: this(PackageManagementServices.ProjectService)
		{
		}
		
		public SettingsProvider(IPackageManagementProjectService projectService)
		{
			this.projectService = projectService;
			projectService.SolutionOpened += OnSettingsChanged;
			projectService.SolutionClosed += OnSettingsChanged;
		}
		
		public event EventHandler SettingsChanged;
		
		void OnSettingsChanged(object sender, SolutionEventArgs e)
		{
			if (SettingsChanged != null) {
				SettingsChanged(this, new EventArgs());
			}
		}
		
		public ISettings LoadSettings()
		{
			try {
				return LoadSettings(GetSolutionDirectory());
			} catch (Exception ex) {
				AddInLog.Log.Error("Unable to load NuGet.Config file.", ex);
			}
			return NullSettings.Instance;
		}
		
		public NuGet.Configuration.ISettings LoadNuGetSettings()
		{
			// The solution's own directory, not the NuGet 2.x .nuget folder LoadSettings() uses: NuGet reads
			// <solution>/NuGet.Config and the ones above it, and dotnet restore ignores .nuget/NuGet.Config.
			// What is read and how a change is saved is NuGet.Configuration's business, not ours.
			return NuGet.Configuration.Settings.LoadDefaultSettings(projectService.OpenSolution?.Directory.ToString());
		}

		string GetSolutionDirectory()
		{
			ISolution solution = projectService.OpenSolution;
			if (solution != null) {
				return Path.Combine(solution.Directory, ".nuget");
			}
			return null;
		}
		
		ISettings LoadSettings(string directory)
		{
			return LoadDefaultSettings(directory);
		}
	}
}
