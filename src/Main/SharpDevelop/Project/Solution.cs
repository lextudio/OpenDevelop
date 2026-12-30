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
using System.ComponentModel;
using System.Drawing.Design;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using System.Xml;
using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.TypeSystem.Utils;

namespace ICSharpCode.SharpDevelop.Project
{
	class Solution : SolutionFolder, IMSBuildSolution, IHasModelThreadAffinity
	{
		static Solution()
		{
			MSBuildInternals.InitializeMSBuildEnvironment();
		}
		
		FileName fileName;
		FileName sdSettingsFileName;
		DirectoryName directory;
		readonly IProjectChangeWatcher changeWatcher;
		readonly IFileService fileService;
		internal Version currVSVersion, minVSVersion;
		
		static readonly Version DefaultVSVersion = new Version(12, 0, 20827, 3);
		static readonly Version DefaultMinVSVersion = new Version(10, 0, 40219, 1);
		
		readonly ModelThreadAffinity threadAffinity = ModelThreadAffinity.ForCurrentThread();

		/// <summary>
		/// Ownership of this solution's model: the creating thread until <see cref="Publish"/>, the main
		/// thread afterwards. Its projects share it (AbstractProject takes it from the load information).
		/// </summary>
		public ModelThreadAffinity ThreadAffinity {
			get { return threadAffinity; }
		}

		/// <summary>
		/// Hands the solution and all of its projects to the main thread and starts what only a live
		/// solution needs: the solution and project file watchers. Called on the main thread when the
		/// solution becomes <see cref="IProjectService.CurrentSolution"/>; idempotent.
		/// </summary>
		internal void Publish()
		{
			if (threadAffinity.IsPublished)
				return;
			threadAffinity.Publish();
			fileService.FileRenamed += FileServiceFileRenamed;
			fileService.FileRemoved += FileServiceFileRemoved;
			changeWatcher.Enable();
		}

		/// <summary>Stops change notifications while the solution writes its own file (no-op before publication).</summary>
		void SuspendChangeWatcher()
		{
			if (threadAffinity.IsPublished)
				changeWatcher.Disable();
		}

		void ResumeChangeWatcher()
		{
			if (threadAffinity.IsPublished)
				changeWatcher.Enable();
		}

		public Solution(FileName fileName, IProjectChangeWatcher changeWatcher, IFileService fileService)
		{
			this.msBuildProjectCollection = CreateProjectCollection();
			this.changeWatcher = changeWatcher;
			this.fileService = fileService;
			this.ConfigurationNames = new SolutionConfigurationOrPlatformNameCollection(this, false);
			this.PlatformNames = new SolutionConfigurationOrPlatformNameCollection(this, true);
			this.projects = new SynchronizedModelCollection<IProject>(new ProjectModelCollection(this));
			this.FileName = fileName;
			this.sdSettingsFileName = new FileName(fileName + ".sdsettings");
			base.Name = fileName.GetFileNameWithoutExtension();
			
			this.globalSections = new SynchronizedModelCollection<SolutionSection>(new NullSafeSimpleModelCollection<SolutionSection>());
			globalSections.CollectionChanged += OnSolutionSectionCollectionChanged;
			
			// FileService events and the change watcher are wired up by Publish: until then the solution
			// may still be owned by the background thread that builds it.
		}
		
		public void Dispose()
		{
			fileService.FileRenamed -= FileServiceFileRenamed;
			fileService.FileRemoved -= FileServiceFileRemoved;
			
			changeWatcher.Dispose();
			foreach (var project in this.Projects) {
				project.Dispose();
			}
		}
		
		/// <summary>
		/// Gets whether the solution is open in the IDE.
		/// </summary>
		internal bool IsLoaded {
			get { return SD.ProjectService.CurrentSolution == this; }
		}
		
		#region FileName
		public event EventHandler FileNameChanged = delegate { };
		
		public FileName FileName {
			get { return fileName; }
			private set {
				if (fileName != value) {
					this.fileName = value;
					this.directory = value.GetParentDirectory();
					UpdateMSBuildProperties();
					FileNameChanged(this, EventArgs.Empty);
				}
			}
		}
		
		public DirectoryName Directory {
			get { return directory; }
		}
		
		public override string Name {
			get {
				return base.Name;
			}
			set {
				string ext = FileName.HasExtension(".slnx") ? ".slnx" : ".sln";
				var newFileName = directory.CombineFile(value + ext);
				SuspendChangeWatcher();
				try {
					if (!SD.FileService.RenameFile(fileName, newFileName, false)) {
						return;
					}
					base.Name = value;
					this.FileName = newFileName;
					changeWatcher.Rename(newFileName);
					var newSettingsFileName = new FileName(newFileName + ".sdsettings");
					if (File.Exists(sdSettingsFileName))
						File.Move(sdSettingsFileName, newSettingsFileName, overwrite: true);
					sdSettingsFileName = newSettingsFileName;
					// The filter the solution was opened with names its file.
					SolutionFilter = SolutionFilter?.WithSolution(newFileName);
				} finally {
					ResumeChangeWatcher();
				}
			}
		}
		#endregion
		
		#region StartupProject
		public event EventHandler StartupProjectChanged = delegate { };
		
		IProject startupProject;
		
		[Browsable(false)]
		public IProject StartupProject {
			get {
				if (startupProject == null) {
					startupProject = AutoDetectStartupProject();
				}
				return startupProject;
			}
			set {
				if (value == null || value.ParentSolution != this)
					throw new ArgumentException();
				bool wasMultiple = HasMultipleStartupProjects;
				if (wasMultiple)
					preferences.SetList(StartupEntriesKey, new List<string>());
				if (startupProject != value) {
					startupProject = value;
					preferences.Set("StartupProject", GetProjectPreferenceKey(value.FileName));
					StartupProjectChanged(this, EventArgs.Empty);
				} else if (wasMultiple) {
					StartupProjectChanged(this, EventArgs.Empty);
				}
			}
		}

		// What makes a project startable can change in its options (a class library given an external program, a start
		// program cleared): the startup consumers (tree, launch target menu) re-read the state then.
		void OnProjectPropertyChanged(object sender, ProjectPropertyChangedEventArgs e)
		{
			if (StartabilityProperties.Affects(e.PropertyName))
				StartupProjectChanged(this, EventArgs.Empty);
		}

		const string StartupEntriesKey = "StartupEntries";

		public bool HasMultipleStartupProjects {
			get { return preferences.GetList<string>(StartupEntriesKey).Count > 0; }
		}

		public IReadOnlyList<StartupEntry> StartupEntries {
			get {
				if (!HasMultipleStartupProjects) {
					var single = StartupProject;
					return single == null ? Array.Empty<StartupEntry>() : new[] { new StartupEntry(single, StartupAction.Start) };
				}
				var result = new List<StartupEntry>();
				foreach (string text in preferences.GetList<string>(StartupEntriesKey)) {
					int bar = text.LastIndexOf('|');
					if (bar < 0 || !Enum.TryParse(text.Substring(bar + 1), out StartupAction action))
						continue;
					var project = FindProjectByPreference(text.Substring(0, bar));
					if (project != null)
						result.Add(new StartupEntry(project, action));
				}
				return result;
			}
		}
		
		public void SetStartupEntries(IEnumerable<StartupEntry> entries)
		{
			if (entries == null)
				throw new ArgumentNullException("entries");
			var list = entries.ToList();
			if (list.Any(e => e.Project == null || e.Project.ParentSolution != this))
				throw new ArgumentException("Every startup project must belong to this solution.", "entries");
			// Keep solution order, one entry per project (as Visual Studio does).
			var ordered = projects.Select(p => list.LastOrDefault(e => e.Project == p)).Where(e => e != null).ToList();
			preferences.SetList(StartupEntriesKey, ordered.Select(e => GetProjectPreferenceKey(e.Project.FileName) + "|" + e.Action).ToList());
			StartupProjectChanged(this, EventArgs.Empty);
		}

		IProject AutoDetectStartupProject()
		{
			return FindProjectByPreference(preferences.Get("StartupProject", string.Empty)) ?? projects.FirstOrDefault(p => p.IsStartable);
		}

		// Preferences written before 2026-12 name a project by its GUID, which only a .sln keeps (see GetProjectPreferenceKey).
		IProject FindProjectByPreference(string key)
		{
			if (string.IsNullOrEmpty(key))
				return null;
			if (Guid.TryParse(key, out Guid id))
				return projects.FirstOrDefault(p => p.IdGuid == id);
			return projects.FirstOrDefault(p => p.FileName != null && string.Equals(GetProjectPreferenceKey(p.FileName), key, StringComparison.OrdinalIgnoreCase));
		}
		#endregion
		
		#region Project list
		readonly IMutableModelCollection<IProject> projects; // = new SynchronizedModelCollection<IProject>(new ProjectModelCollection(this));
		
		sealed class ProjectModelCollection : SimpleModelCollection<IProject>
		{
			Solution solution;
			
			public ProjectModelCollection(Solution solution)
			{
				this.solution = solution;
			}
			
			protected override void OnCollectionChanged(IReadOnlyCollection<IProject> removedItems, IReadOnlyCollection<IProject> addedItems)
			{
				foreach (var project in addedItems) {
					project.ProjectSections.CollectionChanged += solution.OnSolutionSectionCollectionChanged;
					if (project is MSBuildBasedProject addedMSBuildProject)
						addedMSBuildProject.PropertyChanged += solution.OnProjectPropertyChanged;
					project.ConfigurationMapping.Changed += solution.OnProjectConfigurationMappingChanged;
					solution.OnSolutionSectionCollectionChanged(EmptyList<SolutionSection>.Instance, project.ProjectSections);
				}
				foreach (var project in removedItems) {
					project.ProjectSections.CollectionChanged -= solution.OnSolutionSectionCollectionChanged;
					if (project is MSBuildBasedProject removedMSBuildProject)
						removedMSBuildProject.PropertyChanged -= solution.OnProjectPropertyChanged;
					project.ConfigurationMapping.Changed -= solution.OnProjectConfigurationMappingChanged;
					solution.OnSolutionSectionCollectionChanged(project.ProjectSections, EmptyList<SolutionSection>.Instance);
				}
				// If the startup project was removed, reset that property
				bool startupProjectWasRemoved = removedItems.Contains(solution.startupProject);
				if (startupProjectWasRemoved)
					solution.startupProject = null; // this will force auto-detection on the next property access
				base.OnCollectionChanged(removedItems, addedItems);
				// After the event is raised; dispose any removed projects.
				// Note that this method is only called at the end of a batch update.
				// When moving a project from one folder to another, a batch update
				// must be used to prevent the project from being disposed.
				foreach (var project in removedItems)
					project.Dispose();
				if (!startupProjectWasRemoved && removedItems.Count > 0 && solution.HasMultipleStartupProjects)
					solution.StartupProjectChanged(solution, EventArgs.Empty);
				if (startupProjectWasRemoved || (solution.startupProject == null && addedItems.Contains(solution.AutoDetectStartupProject())))
					solution.StartupProjectChanged(solution, EventArgs.Empty);
			}
		}
		
		public IModelCollection<IProject> Projects {
			get { return projects; }
		}
		
		internal IDisposable ReportBatch()
		{
			return projects.BatchUpdate();
		}
		
		internal void ReportRemovedItem(ISolutionItem oldItem)
		{
			if (oldItem is ISolutionFolder) {
				// recurse into removed folders
				foreach (var childItem in ((ISolutionFolder)oldItem).Items) {
					ReportRemovedItem(childItem);
				}
			} else if (oldItem is IProject) {
				projects.Remove((IProject)oldItem);
				// A project that leaves the solution must not stay in the unloaded set: re-adding it
				// later would otherwise bring it back as an unavailable placeholder.
				SetProjectUnloaded(((IProject)oldItem).FileName, false);
			}
		}
		
		internal void ReportAddedItem(ISolutionItem newItem)
		{
			if (newItem is ISolutionFolder) {
				// recurse into added folders
				foreach (var childItem in ((ISolutionFolder)newItem).Items) {
					ReportAddedItem(childItem);
				}
			} else if (newItem is IProject) {
				projects.Add((IProject)newItem);
			}
		}
		#endregion
		
		[Browsable(false)]
		public IEnumerable<ISolutionItem> AllItems {
			get {
				return this.Items.Flatten(i => i is ISolutionFolder ? ((ISolutionFolder)i).Items : null);
			}
		}
		
		readonly IMutableModelCollection<SolutionSection> globalSections;
		
		public IMutableModelCollection<SolutionSection> GlobalSections {
			get { return globalSections; }
		}
		
		void OnProjectConfigurationMappingChanged(object sender, EventArgs e)
		{
			this.IsDirty = true;
		}
		
		void OnSolutionSectionCollectionChanged(IReadOnlyCollection<SolutionSection> oldItems, IReadOnlyCollection<SolutionSection> newItems)
		{
			this.IsDirty = true;
			foreach (var section in oldItems) {
				section.Changed -= OnSolutionSectionChanged;
			}
			foreach (var section in newItems) {
				section.Changed += OnSolutionSectionChanged;
			}
		}
		
		void OnSolutionSectionChanged(object sender, EventArgs e)
		{
			this.IsDirty = true;
		}
		
		public ISolutionItem GetItemByGuid(Guid guid)
		{
			// Maybe we should maintain a dictionary to make these lookups faster?
			// But I don't think lookups by GUID are commonly used...
			return this.AllItems.FirstOrDefault(i => i.IdGuid == guid);
		}
		
		#region Preferences
		Properties preferences = new Properties();
		
		const string UnloadedProjectsKey = "UnloadedProjects";

		/// <summary>The .slnf this solution was opened from, or null for a plain solution. A filter is
		/// authoritative for the session: it decides which projects load, and user unload state is
		/// not consulted or written while it is open.</summary>
		internal SolutionFilter SolutionFilter { get; set; }

		public FileName FilterFileName {
			get { return SolutionFilter?.FilterFileName; }
		}

		/// <summary>Project paths a .slnf listed that the solution does not contain. Opening MSBuild
		/// with such a filter fails loudly; the IDE reports it and loads what does exist.</summary>
		internal IReadOnlyList<string> FilterMissingProjects { get; set; } = Array.Empty<string>();

		/// <summary>The solution-relative paths (forward slashes) of the projects the user unloaded.</summary>
		internal IReadOnlyList<string> UnloadedProjectKeys {
			get { return preferences.GetList<string>(UnloadedProjectsKey); }
		}

		public bool IsProjectUnloaded(FileName projectFile)
		{
			if (projectFile == null)
				return false;
			string key = GetProjectPreferenceKey(projectFile);
			foreach (string candidate in UnloadedProjectKeys) {
				if (string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return false;
		}

		public void SetProjectUnloaded(FileName projectFile, bool unloaded)
		{
			if (projectFile == null)
				throw new ArgumentNullException("projectFile");
			// A filter is authoritative: its project list, not per-user preferences, decides what
			// loads on the next open, so unload/reload inside it must not write preferences.
			if (SolutionFilter != null)
				return;
			string key = GetProjectPreferenceKey(projectFile);
			var keys = new List<string>(UnloadedProjectKeys);
			keys.RemoveAll(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
			if (unloaded)
				keys.Add(key);
			preferences.SetList(UnloadedProjectsKey, keys);
		}

		// The .slnx loader generates a fresh GUID for each project on every load, so the unloaded set
		// and the startup projects cannot be keyed by GUID (VS can, because a .sln stores them). A solution-relative path is
		// stable for both formats and does not change when projects are moved inside the checkout;
		// the store itself is still per solution path, exactly like VS's .suo.
		string GetProjectPreferenceKey(FileName projectFile)
		{
			string relative = FileUtility.GetRelativePath(Directory.ToString(), projectFile.ToString());
			return relative.Replace('\\', '/');
		}

		[Browsable(false)]
		public Properties Preferences {
			get { return preferences; }
		}
		
		Properties sdSettings = new Properties();
		
		[Browsable(false)]
		public Properties SDSettings {
			get { return sdSettings; }
		}
		
		string GetPreferencesKey()
		{
			return "solution:" + fileName.ToString().ToUpperInvariant();
		}
		
		internal void LoadPreferences()
		{
			try {
				preferences = SD.PropertyService.LoadExtraProperties(GetPreferencesKey());
				sdSettings = Properties.Load(sdSettingsFileName);
			} catch (IOException) {
			} catch (XmlException) {
				// ignore errors about inaccessible or malformed files
			}
			// Load active configuration from preferences
			CreateDefaultConfigurationsIfMissing();
			this.ActiveConfiguration = ConfigurationAndPlatform.FromKey(preferences.Get("ActiveConfiguration", "Debug|Any CPU"));
			ValidateConfiguration();
			// We can't set the startup project property yet; LoadPreferences() is called before
			// the projects are loaded into the solution.
			// This is necessary so that the projects can be loaded in the correct configuration
			// - we avoid an expensive configuration switch during solution load.
		}
		
		public event EventHandler PreferencesSaving = delegate { };
		
		public void SavePreferences()
		{
			preferences.Set("ActiveConfiguration", activeConfiguration.ToString());
			PreferencesSaving(this, EventArgs.Empty);
			
			try {
				SD.PropertyService.SaveExtraProperties(GetPreferencesKey(), preferences);
				if (sdSettings.IsDirty) {
					sdSettings.Save(sdSettingsFileName);
				}
			} catch (IOException) {
			} catch (UnauthorizedAccessException) {
				// ignore errors writing to extra properties
			}
		}
		#endregion
		
		/// <summary>
		/// Writes a Visual Studio solution filter (.slnf) that names this solution and every project
		/// that is currently loaded. Unloaded/failed/missing projects are omitted, so the filter opens
		/// with exactly the loaded subset - the same thing Visual Studio's "Save Solution As Filter"
		/// does.
		/// </summary>
		public void SaveSolutionFilter(FileName filterFileName)
		{
			if (filterFileName == null)
				throw new ArgumentNullException("filterFileName");
			string solutionDirectory = Path.GetDirectoryName(FileName.ToString());
			var loadedProjects = AllItems.OfType<IProject>()
				.Where(project => !(project is UnloadedProject) && !(project is ErrorProject) && !(project is MissingProject))
				.Select(project => FileUtility.GetRelativePath(solutionDirectory, project.FileName.ToString()))
				.ToList();
			bool forwardSlashes = FileName.HasExtension(".slnx");
			SolutionFilter.Save(filterFileName, FileName, loadedProjects, forwardSlashes);
		}

		#region Save
		public void Save()
		{
			try {
				SuspendChangeWatcher();
				try {
					// A program that reads the solution at this moment, such as a build, must not lose the change.
					SharingViolationRetry.Run(Write);
				} finally {
					ResumeChangeWatcher();
				}
			} catch (IOException ex) {
				SD.MessageService.ShowErrorFormatted("${res:SharpDevelop.Solution.CannotSave.IOException}", fileName, ex.Message);
			} catch (UnauthorizedAccessException ex) {
				FileAttributes attributes = File.GetAttributes(fileName);
				if ((FileAttributes.ReadOnly & attributes) == FileAttributes.ReadOnly) {
					SD.MessageService.ShowErrorFormatted("${res:SharpDevelop.Solution.CannotSave.ReadOnly}", fileName);
				}
				else
				{
					SD.MessageService.ShowErrorFormatted
					("${res:SharpDevelop.Solution.CannotSave.UnauthorizedAccessException}", fileName, ex.Message);
				}
			}
		}
		
		void Write()
		{
			if (fileName.HasExtension(".slnx")) {
				// SolutionWriter only knows the classic text format; writing it into a .slnx
				// destroys the file (and everything the model does not carry, e.g. per-project
				// configuration rules).
				SlnxSolutionWriter.Write(this);
				return;
			}
			using (var solutionWriter = new SolutionWriter(fileName)) {
				var version = ComputeSolutionVersion();
				solutionWriter.WriteFormatHeader(version);
				solutionWriter.WriteSolutionVersionProperties(version, currVSVersion ?? DefaultVSVersion, minVSVersion ?? DefaultMinVSVersion);
				solutionWriter.WriteSolutionItems(this);
				solutionWriter.WriteGlobalSections(this);
			}
		}

		SolutionFormatVersion ComputeSolutionVersion()
		{
			SolutionFormatVersion version = SolutionFormatVersion.VS2005;
			foreach (var project in this.Projects) {
				if (project.MinimumSolutionVersion > version)
					version = project.MinimumSolutionVersion;
			}
			
			if ((minVSVersion != null || currVSVersion != null) && version < SolutionFormatVersion.VS2012)
				version = SolutionFormatVersion.VS2012;
			return version;
		}
		#endregion
		
		#region MSBuildProjectCollection
		readonly Microsoft.Build.Evaluation.ProjectCollection msBuildProjectCollection;
		
		Microsoft.Build.Evaluation.ProjectCollection CreateProjectCollection()
		{
			var collection = new Microsoft.Build.Evaluation.ProjectCollection();
			string sdkPath = MSBuildInternals.GetLatestSdkPath();
			if (sdkPath != null) {
				foreach (var tv in collection.Toolsets.ToArray()) {
					collection.RemoveToolset(tv.ToolsVersion);
				}
				collection.AddToolset(new Microsoft.Build.Evaluation.Toolset(
					"Current", sdkPath, null, collection, null));
			}
			return collection;
		}
		
		[Browsable(false)]
		public Microsoft.Build.Evaluation.ProjectCollection MSBuildProjectCollection {
			get { return msBuildProjectCollection; }
		}
		
		void UpdateMSBuildProperties()
		{
			var dict = new Dictionary<string, string>();
			MSBuildInternals.AddMSBuildSolutionProperties(this, dict);
			foreach (var pair in dict) {
				msBuildProjectCollection.SetGlobalProperty(pair.Key, pair.Value);
			}
		}
		#endregion
		
		#region Handle FileService.FileRenamed / FileRemoved
		void FileServiceFileRenamed(object sender, FileRenameEventArgs e)
		{
			string oldName = e.SourceFile;
			string newName = e.TargetFile;
			foreach (ISolutionFileItem fileItem in this.AllItems.OfType<ISolutionFileItem>()) {
				if (FileUtility.IsBaseDirectory(oldName, fileItem.FileName)) {
					string newFullName = FileUtility.RenameBaseDirectory(fileItem.FileName, oldName, newName);
					fileItem.FileName = FileName.Create(newFullName);
				}
			}
			
			foreach (IProject project in this.Projects) {
				if (FileUtility.IsBaseDirectory(project.Directory, oldName)) {
					bool includedByImport = false;
					foreach (ProjectItem item in ItemsOf(project)) {
						if (FileUtility.IsBaseDirectory(oldName, item.FileName)) {
							SD.GetRequiredService<IProjectServiceRaiseEvents>().RaiseProjectItemRemoved(new ProjectItemEventArgs(project, item));
							try {
								item.FileName = FileName.Create(FileUtility.RenameBaseDirectory(item.FileName, oldName, newName));
							} catch (InvalidOperationException) {
								// The item comes from an import (an SDK's default globs): it cannot be edited, and the
								// next evaluation finds the file under its new name.
								includedByImport = true;
								continue;
							}
							SD.GetRequiredService<IProjectServiceRaiseEvents>().RaiseProjectItemAdded(new ProjectItemEventArgs(project, item));
						}
					}
					if (includedByImport)
						(project as MSBuildBasedProject)?.PerformUpdateOnProjectFile(() => { });
				}
			}
		}
		
		static IReadOnlyList<ProjectItem> ItemsOf(IProject project)
			=> (project as AbstractProject)?.GetItemsOfAllFrameworks() ?? project.Items.ToArray();

		void FileServiceFileRemoved(object sender, FileEventArgs e)
		{
			string fileName = e.FileName;
			
			foreach (ISolutionFileItem fileItem in this.AllItems.OfType<ISolutionFileItem>().ToArray()) {
				if (FileUtility.IsBaseDirectory(fileName, fileItem.FileName)) {
					fileItem.ParentFolder.Items.Remove(fileItem);
				}
			}
			
			foreach (IProject project in this.Projects) {
				if (FileUtility.IsBaseDirectory(project.Directory, fileName)) {
					foreach (ProjectItem item in ItemsOf(project)) {
						if (FileUtility.IsBaseDirectory(fileName, item.FileName)) {
							project.Items.Remove(item);
						}
					}
				}
			}
		}
		#endregion
		
		public bool IsReadOnly {
			get {
				try {
					FileAttributes attributes = File.GetAttributes(fileName);
					return ((FileAttributes.ReadOnly & attributes) == FileAttributes.ReadOnly);
				} catch (FileNotFoundException) {
					return false;
				} catch (DirectoryNotFoundException) {
					return true;
				}
			}
		}
		
		#region IConfigurable implementation
		ConfigurationAndPlatform activeConfiguration = new ConfigurationAndPlatform("Debug", "AnyCPU");
		
		public ConfigurationAndPlatform ActiveConfiguration {
			get { return activeConfiguration; }
			set {
				if (value.Configuration == null || value.Platform == null)
					throw new ArgumentNullException();
				
				if (activeConfiguration != value) {
					activeConfiguration = value;
					
					// Apply changed configuration to all projects:
					foreach (var project in this.Projects) {
						project.ActiveConfiguration = project.ConfigurationMapping.GetProjectConfiguration(value);
					}
					
					ActiveConfigurationChanged(this, EventArgs.Empty);
				}
			}
		}
		
		public event EventHandler ActiveConfigurationChanged = delegate { };
		
		[Browsable(false)]
		public IConfigurationOrPlatformNameCollection ConfigurationNames { get; private set; }
		[Browsable(false)]
		public IConfigurationOrPlatformNameCollection PlatformNames { get; private set; }
		
		void CreateDefaultConfigurationsIfMissing()
		{
			if (this.ConfigurationNames.Count == 0) {
				this.ConfigurationNames.Add("Debug");
				this.ConfigurationNames.Add("Release");
			}
			if (this.PlatformNames.Count == 0) {
				this.PlatformNames.Add("Any CPU");
			}
		}
		
		void ValidateConfiguration()
		{
			string config = this.ActiveConfiguration.Configuration;
			string platform = this.ActiveConfiguration.Platform;
			if (!this.ConfigurationNames.Contains(config))
				config = this.ConfigurationNames.First();
			if (!this.PlatformNames.Contains(platform))
				platform = this.PlatformNames.First();
			this.ActiveConfiguration = new ConfigurationAndPlatform(config, platform);
		}
		#endregion
		
		#region ICanBeDirty implementation
		public event EventHandler IsDirtyChanged;
		
		bool isDirty;
		
		[Browsable(false)]
		public bool IsDirty {
			get { return isDirty; }
			set {
				if (isDirty != value) {
					isDirty = value;
					
					if (IsDirtyChanged != null) {
						IsDirtyChanged(this, EventArgs.Empty);
					}
				}
			}
		}
		#endregion
		
		// Note: FormatterSettings (PropertyGrid UITypeEditor pseudo-editor for the solution formatting
		// options dialog) was removed - System.Drawing.Design.UITypeEditor/PropertyGrid hosting is
		// WinForms-only and out of MVP scope (PropertyPad is excluded entirely).

		public override string ToString()
		{
			return "[Solution " + fileName + " with " + projects.Count + " projects]";
		}
		
		public Version VSVersion {
			get { return currVSVersion; }
		}
		
		public Version MinVSVersion {
			get { return minVSVersion; }
		}
	}
}
						
