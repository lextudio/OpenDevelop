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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Dom;
using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Exceptions;
using ICSharpCode.SharpDevelop.Project.PortableLibrary;
using MSBuild = Microsoft.Build.Evaluation;
using ICSharpCode.TypeSystem.Utils;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// A project that is based on an MSBuild project file.
	/// 
	/// Thread-safety: most members are thread-safe, but direct accesses on the underlying MSBuildProject
	/// require locking on the SyncRoot. Methods that return underlying MSBuild objects require that
	/// the caller locks on the SyncRoot.
	/// </summary>
	public class MSBuildBasedProject : AbstractProject
	{
		/// <summary>
		/// The project collection that contains this project.
		/// </summary>
		internal ProjectCollection MSBuildProjectCollection {
			// An MSBuild-based project can only be evaluated by a solution that evaluates MSBuild
			// in-process; a cast failure here means one was constructed under a solution that does
			// not, which is a programming error rather than a runtime condition to handle.
			get { return ((IMSBuildSolution)ParentSolution).MSBuildProjectCollection; }
		}
		
		/// <summary>
		/// The underlying MSBuild project.
		/// </summary>
		ProjectRootElement projectFile;
		
		/// <summary>
		/// The '.user' part of the project.
		/// </summary>
		ProjectRootElement userProjectFile;
		
		/// <summary>
		/// A list of project properties that are saved after the normal properties.
		/// Use this for properties that could reference other properties, e.g.
		/// PostBuildEvent references OutputPath.
		/// </summary>
		protected readonly ISet<string> saveAfterImportsProperties = new SortedSet<string>(MSBuildInternals.PropertyNameComparer) {
			"PostBuildEvent",
			"PreBuildEvent"
		};
		
		public override void Dispose()
		{
			DisposeThisClass();
		}
		
		void DisposeThisClass()
		{
			base.Dispose();
			UnloadCurrentlyOpenProject();
			// unload project + userProject:
			projectFile = null;
			userProjectFile = null;
		}
		
		/// <summary>
		/// Gets the MSBuild.Construction project file.
		/// You must lock on the project's SyncRoot before accessing the MSBuild project file!
		/// </summary>
		[Browsable(false)]
		public ProjectRootElement MSBuildProjectFile {
			get {
				if (projectFile == null)
					throw new ObjectDisposedException("MSBuildBasedProject");
				Debug.Assert(Monitor.IsEntered(SyncRoot));
				return projectFile;
			}
		}
		
		/// <summary>
		/// Gets the MSBuild.Construction project file.
		/// You must lock on the project's SyncRoot before accessing the MSBuild project file!
		/// </summary>
		[Browsable(false)]
		public ProjectRootElement MSBuildUserProjectFile {
			get {
				if (projectFile == null)
					throw new ObjectDisposedException("MSBuildBasedProject");
				Debug.Assert(Monitor.IsEntered(SyncRoot));
				return userProjectFile;
			}
		}
		
		public override SolutionFormatVersion MinimumSolutionVersion {
			get {
				lock (SyncRoot) {
					// This property is called by CSharpProject.StartBuild (and other derived StartBuild methods),
					// so it's important that we throw an ObjectDisposedException for disposed projects.
					// The build engine will handle this exception (occurs when unloading a project while a build is running)
					if (projectFile == null)
						throw new ObjectDisposedException("MSBuildBasedProject");
					// SDK-style projects (<Project Sdk="...">) never set ToolsVersion at all - it's a
					// legacy-format-only attribute. Treating an empty ToolsVersion as "VS2005" (as the
					// branch below does for genuinely old projects) misidentifies every modern
					// SDK-style project - C#, F#, VB alike - as needing the "upgrade this old project"
					// wizard (see doc/technotes/roslyn.md session notes: this is what's behind
					// IUpgradableProject.UpgradeDesired firing incorrectly for VB.NET SDK-style
					// projects, and reproduces the same way for F#'s .fsproj).
					if (!string.IsNullOrEmpty(projectFile.Sdk)) {
						return SolutionFormatVersion.VS2012;
					} else if (string.IsNullOrEmpty(projectFile.ToolsVersion) || projectFile.ToolsVersion == "2.0") {
						return SolutionFormatVersion.VS2005;
					} else if (projectFile.ToolsVersion == "3.0" || projectFile.ToolsVersion == "3.5") {
						return SolutionFormatVersion.VS2008;
					} else {
						return SolutionFormatVersion.VS2010;
					}
				}
			}
		}
		
		public event EventHandler MinimumSolutionVersionChanged;
		
		public override Guid IdGuid {
			get {
				return base.IdGuid;
			}
			set {
				if (base.IdGuid != value) {
					base.IdGuid = value;
					// Save changed GUID to project file
					SetPropertyInternal(null, null, ProjectGuidPropertyName, value.ToString("B").ToUpperInvariant(), PropertyStorageLocations.Base, true);
				}
			}
		}
		
		public string ToolsVersion {
			get { return projectFile.ToolsVersion; }
			protected internal set {
				PerformUpdateOnProjectFile(
					delegate {
						projectFile.ToolsVersion = value;
						userProjectFile.ToolsVersion = value;
					});
				
				if (MinimumSolutionVersionChanged != null)
					MinimumSolutionVersionChanged(this, EventArgs.Empty);
			}
		}
		
		[Browsable(false)]
		public bool IsSdkStyleProject {
			get {
				lock (SyncRoot) {
					if (projectFile == null)
						throw new ObjectDisposedException("MSBuildBasedProject");
					return !string.IsNullOrEmpty(projectFile.Sdk);
				}
			}
		}
		
		public void PerformUpdateOnProjectFile(Action action)
		{
			if (action == null)
				throw new ArgumentNullException("action");
			lock (SyncRoot) {
				UnloadCurrentlyOpenProject();
				action();
				CreateItemsListFromMSBuild();
			}
		}
		
		/// <summary>
		/// Re-reads this project's .csproj (and .csproj.user, if present) from disk and rebuilds
		/// the in-memory Items list from the fresh evaluation — for when the project file changes
		/// outside the IDE. Deliberately narrower than the initial load in <see cref="LoadProjectInternal"/>:
		/// it does not re-run the interactive ToolsVersion-upgrade prompt or re-read the project GUID,
		/// since those are one-time-load concerns not expected to matter for an external edit reload.
		/// </summary>
		public void ReloadFromDisk()
		{
			string extensionsDirectory = GetExtensionsDirectory();
			ReloadCentralPackageVersions();
			foreach (string import in GetImportTimes().Keys)
				MSBuildInternals.ReloadChangedImport(MSBuildProjectCollection, import);
			PerformUpdateOnProjectFile(delegate {
				MSBuildInternals.ReloadRestoredImports(MSBuildProjectCollection, extensionsDirectory, Path.GetFileName(this.FileName.ToString()));
				// ProjectRootElement.Open(path, collection) returns the collection's cached instance
				// for a path it has already loaded — it does NOT notice the file changed on disk.
				// Reload(throwIfUnsavedChanges: false) forces the existing ProjectRootElement to
				// re-read its content from disk, discarding any in-memory-only changes in favor of
				// what's actually on disk (the whole point of an external-edit reload).
				if (projectFile != null && File.Exists(this.FileName.ToString())) {
					projectFile.Reload(false);
				} else {
					projectFile = OpenRootElement(this.FileName.ToString());
				}

				string userFileName = this.FileName + ".user";
				if (File.Exists(userFileName)) {
					if (userProjectFile != null && userProjectFile.FullPath == userFileName) {
						userProjectFile.Reload(false);
					} else {
						userProjectFile = OpenRootElement(userFileName);
					}
				} else {
					userProjectFile = ProjectRootElement.Create(userFileName, MSBuildProjectCollection);
				}
			});
		}

		// OpenConfiguration/OpenCurrentConfiguration (used below) are used unconditionally elsewhere
		// in this class (e.g. GetEvaluatedProperty) and already proven to work under HAS_UNO - see
		// MtpTestProject.ResolveAssemblyDll's use of GetEvaluatedProperty("OutputPath", ...) in
		// doc/technotes/unit-testing.md. This was previously guarded #if !HAS_UNO with no capability
		// reason; removed so SDK-style dependency/display-item resolution (ProjectDisplayItems.cs,
		// doc/technotes/solution-explorer.md) is a real, live code path for both hosts, not dead code
		// kept only for source parity.
		public IReadOnlyList<EvaluatedProjectItem> GetEvaluatedProjectItems()
		{
			var targetFramework = ProjectTargetFrameworkService.GetActiveTargetFramework(this);
			using (var c = string.IsNullOrEmpty(targetFramework)
				? OpenCurrentConfiguration()
				: OpenConfiguration(null, null, targetFramework, reuseTargetFrameworkEvaluation: false)) {
				// An editor or git may have changed the versions of the packages; nothing watches that file.
				ReloadCentralPackageVersions(c.Project, onlyIfChanged: true);
				c.Project.ReevaluateIfNecessary();
				return GetEvaluatedProjectItems(c.Project);
			}
		}

		/// <summary>
		/// Every file the current configuration's evaluation read: the project file itself and each
		/// import (SDK props/targets, Directory.Build.*, Directory.Packages.props, NuGet-generated
		/// nuget.g.props/targets, ...). A result derived from the evaluation can only change when one
		/// of these does, which is what makes them a cache key.
		/// </summary>
		public IReadOnlyList<string> GetEvaluationInputFiles()
		{
			using (var c = OpenCurrentConfiguration()) {
				return new[] { c.Project.FullPath }
					.Concat(c.Project.Imports.Select(import => import.ImportedProject.FullPath))
					.Where(path => !string.IsNullOrEmpty(path))
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.ToArray();
			}
		}

		static readonly string[] automaticImports = { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" };

		/// <summary>
		/// The imported files a user may change, with the time each had when it was read; null for one that does not exist but
		/// would be imported. Without the files of the SDK, of packages and of a restore. Evaluates nothing: empty for a project
		/// that was not evaluated yet.
		/// </summary>
		internal Dictionary<string, DateTime?> GetImportTimes()
		{
			var times = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
			lock (SyncRoot) {
				var evaluations = targetFrameworkProjects.Values.Prepend(currentlyOpenProject).Where(project => project != null).ToArray();
				if (evaluations.Length == 0)
					return times;
				var generated = new[] { "NetCoreRoot", "MSBuildExtensionsPath", "NuGetPackageRoot", "MSBuildProjectExtensionsPath" }
					.Select(name => evaluations[0].GetPropertyValue(name)).Where(path => path.Length > 0)
					.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, Directory.ToString())) + Path.DirectorySeparatorChar)
					.Append(FileName + ".user").ToArray(); // written by the IDE itself
				foreach (var import in evaluations.SelectMany(project => project.Imports).Select(import => import.ImportedProject)) {
					if (!string.IsNullOrEmpty(import.FullPath) && !generated.Any(path => import.FullPath.StartsWith(path, StringComparison.OrdinalIgnoreCase)))
						times[import.FullPath] = import.LastWriteTimeWhenRead.ToUniversalTime();
				}
			}
			// The nearest one counts, so a new file above it changes nothing.
			foreach (string name in automaticImports) {
				for (var directory = new DirectoryInfo(Directory.ToString()); directory != null; directory = directory.Parent) {
					string file = Path.Combine(directory.FullName, name);
					if (File.Exists(file))
						break;
					times.TryAdd(file, null);
				}
			}
			return times;
		}

		static EvaluatedProjectItem[] GetEvaluatedProjectItems(MSBuild.Project project)
		{
			return project.AllEvaluatedItems
				.Select(item => new EvaluatedProjectItem(
					item.ItemType,
					item.EvaluatedInclude,
					// Use the final evaluated metadata, including values supplied by imported SDK
					// targets and item definitions. DirectMetadata only contains values written on
					// the item itself and loses Link/DependentUpon-style project-system semantics.
					item.Metadata.ToDictionary(metadata => metadata.Name, metadata => metadata.EvaluatedValue, MSBuildInternals.PropertyNameComparer)))
				.ToArray();
		}

		public override IEnumerable<ReferenceProjectItem> ResolveAssemblyReferences(CancellationToken cancellationToken)
		{
			ReferenceProjectItem[] additionalItems = {
				new ReferenceProjectItem(this, "mscorlib")
			};
			return SD.MSBuildEngine.ResolveAssemblyReferences(this, additionalItems);
		}
		
		#region Create new project
		public MSBuildBasedProject(ProjectCreateInformation information)
			: base(information)
		{
			this.itemsCollection = new ProjectItemCollection(this);
			this.configurationNames = new MSBuildConfigurationOrPlatformNameCollection(this, false);
			this.platformNames = new MSBuildConfigurationOrPlatformNameCollection(this, true);
			bool sdkStyle = !string.IsNullOrEmpty(information.Sdk);
			// ProjectRootElement.Create's parameterless overload defaults to writing BOTH an XML
			// declaration and an explicit ToolsVersion="Current" attribute on save
			// (NewProjectFileOptions.IncludeXmlDeclaration|IncludeToolsVersion) - exactly the
			// <?xml ...?>/ToolsVersion="Current"/xmlns=".../2003" noise that made a first attempt at
			// this look like it hadn't gone SDK-style at all, even though Sdk was set correctly.
			// None of it is on any real SDK-style project in this repo. NewProjectFileOptions.None
			// suppresses both; the legacy path keeps the original defaults unchanged.
			this.projectFile = sdkStyle
				? ProjectRootElement.Create(MSBuildProjectCollection, Microsoft.Build.Evaluation.NewProjectFileOptions.None)
				: ProjectRootElement.Create(MSBuildProjectCollection);
			this.userProjectFile = ProjectRootElement.Create(MSBuildProjectCollection);
			
			projectFile.FullPath = information.FileName;
			userProjectFile.FullPath = information.FileName + ".user";
			
			if (sdkStyle) {
				// Modern SDK-style skeleton: <Project Sdk="...">, nothing else. This is the exact
				// shape every hand-authored/migrated modern project in this repo already has -
				// zero ToolsVersion, ProjectGuid, ProjectTypeGuids, or PlatformTarget dance, all of
				// which are legacy-project-format concerns the SDK's own implicit defaults replace.
				// IdGuid/TypeGuid still exist on the in-memory IProject (used by the solution file
				// writer), they are simply never written into the .csproj itself - matching how
				// every real SDK-style project in this repo already looks on disk.
				projectFile.Sdk = information.Sdk;
				projectFile.DefaultTargets = null;
			} else {
				// Legacy skeleton - unchanged from before, so every existing template (25 C#
				// templates alone) that doesn't opt in keeps generating byte-for-byte the same
				// project file it always has.
				projectFile.ToolsVersion = "4.0";
				projectFile.DefaultTargets = "Build";
				
				projectFile.AddProperty(ProjectGuidPropertyName, IdGuid.ToString("B").ToUpperInvariant());
				projectFile.AddProperty("ProjectTypeGuids", TypeGuid.ToString("B").ToUpperInvariant());
				AddGuardedProperty("Configuration", information.ActiveProjectConfiguration.Configuration);
				AddGuardedProperty("Platform", information.ActiveProjectConfiguration.Platform);
				
				string platform = information.ActiveProjectConfiguration.Platform;
				if (ConfigurationAndPlatform.ConfigurationNameComparer.Equals(platform, "x86"))
					SetProperty(null, platform, "PlatformTarget", "x86", PropertyStorageLocations.PlatformSpecific, false);
				else
					SetProperty(null, platform, "PlatformTarget", "AnyCPU", PropertyStorageLocations.PlatformSpecific, false);
			}
			LoadConfigurationPlatformNamesFromMSBuild();
			isLoading = false;
		}
		
		/// <summary>
		/// The MSBuild property used to store the project's IdGuid.
		/// The IdGuid is only stored in the project file to make multiple solutions use the same
		/// GUID for the project when the project is added to multiple solutions. However, the actual
		/// GUID used for the project in the solution can differ from the GUID in the project file -
		/// SharpDevelop does not try to correct mismatches but simply always use the value from the solution.
		/// SharpDevelop creates a new GUID for the solution when the project GUID cannot be used because it
		/// would conflict with another project. This happens when one project is created by copying another project.
		/// </summary>
		public const string ProjectGuidPropertyName = "ProjectGuid";
		
		/// <summary>
		/// Adds a guarded property:
		/// &lt;<paramref name="name"/> Condition=" '$(<paramref name="name"/>)' == '' "
		/// </summary>
		protected void AddGuardedProperty(string name, string value)
		{
			AddConditionalProperty(name, value, " '$(" + name + ")' == '' ");
		}
		
		protected void AddConditionalProperty(string name, string value, string condition)
		{
			lock (SyncRoot) {
				projectFile.AddProperty(name, value).Condition = condition;
			}
		}
		
		/// <summary>
		/// Adds an MSBuild import to the project.
		/// </summary>
		protected void AddImport(string importedProjectFile, string condition)
		{
			lock (SyncRoot) {
				projectFile.AddImport(importedProjectFile).Condition = condition;
			}
		}
		#endregion
		
		#region Get Property
		/// <summary>
		/// Retrieves the evaluated property '<paramref name="propertyName"/>' from the
		/// active configuration/platform. This method can retrieve any MSBuild property, including those
		/// defined in imported .target files.
		/// </summary>
		/// <param name="propertyName">The name of the MSBuild property to read.</param>
		/// <returns>The evaluated value of the property, or null if the property doesn't exist</returns>
		public string GetEvaluatedProperty(string propertyName)
		{
			using (var c = OpenCurrentConfiguration()) {
				return c.Project.GetPropertyValue(propertyName);
			}
		}

		public string GetEvaluatedProperty(string propertyName, string targetFramework)
		{
			using (var c = string.IsNullOrEmpty(targetFramework)
				? OpenCurrentConfiguration()
				: OpenConfiguration(null, null, targetFramework)) {
				return c.Project.GetPropertyValue(propertyName);
			}
		}
		
		/// <summary>
		/// Retrieves evaluated properties, imported ones included, with one evaluation. A null configuration or platform is
		/// the active one; a null target framework leaves it to the project. An undefined property is an empty string.
		/// </summary>
		public IReadOnlyDictionary<string, EvaluatedProjectProperty> GetEvaluatedProperties(string configuration, string platform, string targetFramework, IEnumerable<string> propertyNames)
		{
			using (var c = OpenConfiguration(configuration, platform, targetFramework)) {
				return propertyNames.Distinct(MSBuildInternals.PropertyNameComparer)
					.ToDictionary(name => name, name => {
						var property = c.Project.GetProperty(name);
						return property == null ? default : new EvaluatedProjectProperty(property.EvaluatedValue, property.UnevaluatedValue,
							property.Xml?.ContainingProject.FullPath, property.IsGlobalProperty, property.IsEnvironmentProperty, property.IsReservedProperty);
					}, MSBuildInternals.PropertyNameComparer);
			}
		}

		/// <summary>The value of every evaluated property, imported ones included, for the configuration and platform.</summary>
		internal IReadOnlyDictionary<string, string> GetEvaluatedPropertyValues(string configuration, string platform)
		{
			using (var c = OpenConfiguration(configuration, platform)) {
				return c.Project.Properties.ToDictionary(p => p.Name, p => p.EvaluatedValue, MSBuildInternals.PropertyNameComparer);
			}
		}

		/// <summary>A property as an evaluation left it; the file is the one that set it last, or null when none did.</summary>
		public readonly record struct EvaluatedProjectProperty(string Value, string UnevaluatedValue, string File, bool IsGlobal, bool IsEnvironment, bool IsReserved);

		/// <summary>
		/// Retrieves the evaluated property '<paramref name="propertyName"/>' from the
		/// specified configuration/platform.
		/// </summary>
		/// <param name="configuration">The configuration to use.</param>
		/// <param name="platform">The platform to use.</param>
		/// <param name="propertyName">The name of the MSBuild property to read.</param>
		/// <returns>The evaluated value of the property, or null if the property doesn't exist</returns>
		public string GetProperty(string configuration, string platform, string propertyName)
		{
			PropertyStorageLocations tmp;
			return GetProperty(configuration, platform, propertyName, out tmp);
		}
		
		/// <summary>
		/// Retrieves the evaluated property '<paramref name="propertyName"/>' from the
		/// specified configuration/platform.
		/// </summary>
		/// <param name="configuration">The configuration to use.</param>
		/// <param name="platform">The platform to use.</param>
		/// <param name="propertyName">The name of the MSBuild property to read.</param>
		/// <param name="location">[Out], the storage location where the property was found</param>
		/// <returns>The evaluated value of the property, or null if the property doesn't exist</returns>
		public string GetProperty(string configuration, string platform, string propertyName,
		                          out PropertyStorageLocations location)
		{
			using (var c = OpenConfiguration(configuration, platform)) {
				bool wasHiddenByImportedProperty;
				var prop = c.GetNonImportedProperty(propertyName, out wasHiddenByImportedProperty);
				if (prop != null) {
					location = c.GetLocation(prop);
					return prop.EvaluatedValue;
				} else if (wasHiddenByImportedProperty) {
					string unevaluated = GetAnyUnevaluatedPropertyValue(configuration, platform, propertyName, out location);
					if (unevaluated != null) {
						return c.Project.ExpandString(unevaluated);
					}
					return null;
				} else {
					location = PropertyStorageLocations.Unknown;
					return null;
				}
			}
		}
		
		/// <summary>
		/// Retrieves the raw value of the property '<paramref name="propertyName"/>' from the
		/// current configuration/platform.
		/// </summary>
		/// <param name="propertyName">The name of the MSBuild property to read.</param>
		/// <returns>The raw value of the property, or null if the property doesn't exist</returns>
		public string GetUnevalatedProperty(string propertyName)
		{
			return GetUnevalatedProperty(this.ActiveConfiguration.Configuration, this.ActiveConfiguration.Platform, propertyName);
		}
		
		/// <summary>
		/// Retrieves the raw value of the property '<paramref name="propertyName"/>' from the
		/// specified configuration/platform.
		/// </summary>
		/// <param name="configuration">The configuration to use.</param>
		/// <param name="platform">The platform to use.</param>
		/// <param name="propertyName">The name of the MSBuild property to read.</param>
		/// <returns>The raw value of the property, or null if the property doesn't exist</returns>
		public string GetUnevalatedProperty(string configuration, string platform,
		                                    string propertyName)
		{
			PropertyStorageLocations tmp;
			return GetUnevalatedProperty(configuration, platform, propertyName, out tmp);
		}
		
		/// <summary>
		/// Retrieves the raw value of the property '<paramref name="propertyName"/>' from the
		/// specified configuration/platform.
		/// </summary>
		/// <param name="configuration">The configuration to use.</param>
		/// <param name="platform">The platform to use.</param>
		/// <param name="propertyName">The name of the MSBuild property to read.</param>
		/// <param name="location">[Out], the storage location where the property was found</param>
		/// <returns>The raw value of the property, or null if the property doesn't exist</returns>
		public string GetUnevalatedProperty(string configuration, string platform,
		                                    string propertyName,
		                                    out PropertyStorageLocations location)
		{
			using (var c = OpenConfiguration(configuration, platform)) {
				bool wasHiddenByImportedProperty;
				var prop = c.GetNonImportedProperty(propertyName, out wasHiddenByImportedProperty);
				if (prop != null) {
					location = c.GetLocation(prop);
					return prop.UnevaluatedValue;
				} else if (wasHiddenByImportedProperty) {
					return GetAnyUnevaluatedPropertyValue(configuration, platform, propertyName, out location);
				} else {
					location = PropertyStorageLocations.Unknown;
					return null;
				}
			}
		}
		
		/// <summary>
		/// Reads the Directory.Packages.props of the project again after it was changed on disk. MSBuild keeps one copy of it
		/// for all projects of the solution, so each of them then has the new versions.
		/// </summary>
		internal void ReloadCentralPackageVersions()
		{
			using (var c = OpenCurrentConfiguration())
				ReloadCentralPackageVersions(c.Project, onlyIfChanged: false);
		}

		void ReloadCentralPackageVersions(MSBuild.Project evaluated, bool onlyIfChanged)
		{
			string file = evaluated.GetPropertyValue("DirectoryPackagesPropsPath");
			if (!string.IsNullOrEmpty(file))
				MSBuildInternals.ReloadImport(MSBuildProjectCollection, Path.GetFullPath(file, Directory.ToString()), onlyIfChanged);
		}

		public void ReevaluateIfNecessary()
		{
			using (var c = OpenCurrentConfiguration()) {
				c.Project.ReevaluateIfNecessary();
			}
		}
		
		MSBuild.Project currentlyOpenProject;
		
		/// <summary>
		/// Per-TargetFramework evaluations of the active configuration, kept like
		/// <see cref="currentlyOpenProject"/>. Every TFM-specific read (the active TFM's items for
		/// Solution Explorer and the language service, an output path for the test runner, ...)
		/// used to evaluate the whole project afresh and unload it again: a full MSBuild evaluation
		/// per property read, on the UI thread while a solution opened (doc/technotes/fast-mode.md).
		/// Keyed by configuration, platform and TFM; ReevaluateIfNecessary picks up edits.
		/// </summary>
		static readonly bool CacheTargetFrameworkEvaluations = Environment.GetEnvironmentVariable("OD_CACHE_TFM_EVALUATIONS") != "0";

		DateTime currentlyOpenEvaluatedAt = DateTime.MinValue;

		/// <summary>
		/// Re-evaluates the kept evaluations on their next use. A build changes what a project
		/// imports - restore writes obj/*.nuget.g.props/.targets - so whoever records a project's
		/// inputs right after a build (FastUpToDateCheck) must not read them from an evaluation
		/// made before it.
		/// </summary>
		public void RefreshEvaluation()
		{
			lock (SyncRoot) {
				MSBuildInternals.ReloadRestoredImports(MSBuildProjectCollection, GetExtensionsDirectory(), Path.GetFileName(this.FileName.ToString()));
				currentlyOpenProject?.MarkDirty();
				currentlyOpenEvaluatedAt = DateTime.UtcNow;
				foreach (var key in new List<string>(targetFrameworkProjects.Keys)) {
					targetFrameworkProjects[key].MarkDirty();
					targetFrameworkEvaluatedAt[key] = DateTime.UtcNow;
				}
			}
		}

		/// <summary>
		/// Names the state of the files a restore writes for this project: it stays the same when a restore had nothing to do.
		/// project.nuget.cache is among them because it alone is written when a missing package was fetched again.
		/// </summary>
		public string GetRestoreOutputState()
		{
			string directory = GetExtensionsDirectory(), name = Path.GetFileName(this.FileName.ToString());
			return string.Join("|", new[] { "project.assets.json", "project.nuget.cache", name + ".nuget.g.props", name + ".nuget.g.targets" }
				.Select(file => new FileInfo(Path.Combine(directory, file)))
				.Select(file => file.Exists ? file.Length + "," + file.LastWriteTimeUtc.Ticks : "absent"));
		}

		/// <summary>Whether a restore has ended for this project at some time, so that its references to packages are known.</summary>
		internal bool WasRestored => File.Exists(Path.Combine(GetExtensionsDirectory(), "project.assets.json"));

		/// <summary>Where a restore writes its files (obj, unless the project moves it), from an evaluation that is already open.</summary>
		string GetExtensionsDirectory()
		{
			lock (SyncRoot) {
				var project = currentlyOpenProject ?? System.Linq.Enumerable.FirstOrDefault(targetFrameworkProjects.Values);
				string directory = project?.GetPropertyValue("MSBuildProjectExtensionsPath");
				return string.IsNullOrEmpty(directory) ? Path.Combine(this.Directory.ToString(), "obj") : directory;
			}
		}

		readonly Dictionary<string, MSBuild.Project> targetFrameworkProjects = new Dictionary<string, MSBuild.Project>(StringComparer.OrdinalIgnoreCase);

		readonly Dictionary<string, DateTime> targetFrameworkEvaluatedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// True if a file may have been added, removed or renamed under the project directory since
		/// <paramref name="sinceUtc"/>: each of those updates its directory's write time, while
		/// editing a file's content (which cannot change an item list) does not. bin, obj and hidden
		/// directories are skipped; they change on every build and hold no project items.
		/// </summary>
		bool ProjectTreeChangedSince(DateTime sinceUtc)
		{
			try {
				var pending = new Stack<string>();
				pending.Push(this.Directory.ToString());
				while (pending.Count > 0) {
					var directory = pending.Pop();
					if (System.IO.Directory.GetLastWriteTimeUtc(directory) >= sinceUtc)
						return true;
					foreach (var child in System.IO.Directory.EnumerateDirectories(directory)) {
						var name = System.IO.Path.GetFileName(child);
						if (name.StartsWith(".", StringComparison.Ordinal)
						    || string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase)
						    || string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
							continue;
						pending.Push(child);
					}
				}
				return false;
			} catch (Exception) {
				return true;
			}
		}

		void UnloadCurrentlyOpenProject()
		{
			if (currentlyOpenProject != null) {
				MSBuildInternals.UnloadProject(MSBuildProjectCollection, currentlyOpenProject);
				currentlyOpenProject = null;
			}
			foreach (var project in targetFrameworkProjects.Values)
				MSBuildInternals.UnloadProject(MSBuildProjectCollection, project);
			targetFrameworkProjects.Clear();
			targetFrameworkEvaluatedAt.Clear();
		}
		
		/// <summary>
		/// Creates an MSBuild project instance.
		/// This method is thread-safe.
		/// </summary>
		public Microsoft.Build.Execution.ProjectInstance CreateProjectInstance()
		{
			using (var c = OpenCurrentConfiguration()) {
				return c.Project.CreateProjectInstance();
			}
		}
		
		/// <summary>
		/// The global properties a project is evaluated with for a configuration: the build engine's
		/// global properties plus Configuration/Platform (and TargetFramework when pinned). The
		/// solution's own properties live on its ProjectCollection and apply on top. Shared with the
		/// solution loader's parallel pre-evaluation, whose results are only reused when they were
		/// made with exactly these properties.
		/// </summary>
		public static Dictionary<string, string> CreateEvaluationGlobalProperties(string configuration, string platform, string targetFramework = null)
		{
			var globalProps = new Dictionary<string, string>(MSBuildInternals.PropertyNameComparer);
			var msbuildEngine = SD.Services.GetService<IMSBuildEngine>();
			if (msbuildEngine != null) {
				foreach (var kv in msbuildEngine.GlobalBuildProperties)
					globalProps[kv.Key] = kv.Value;
			}
			globalProps["Configuration"] = configuration;
			globalProps["Platform"] = platform;
			if (!string.IsNullOrEmpty(targetFramework))
				globalProps["TargetFramework"] = targetFramework;
			return globalProps;
		}

		/// <summary>
		/// calls OpenConfiguration for the current configuration
		/// </summary>
		ConfiguredProject OpenCurrentConfiguration()
		{
			return OpenConfiguration(null, null);
		}
		
		/// <summary>
		/// Provides access to the underlying MSBuild.Evaluation project.
		/// Usage:
		/// using (ConfiguredProject c = OpenCurrentConfiguration()) {
		///    // access c.Project only in this block
		/// }
		/// This method is thread-safe: calling it locks the SyncRoot. You have to dispose
		/// the ConfiguredProject instance to unlock the SyncRoot.
		/// </summary>
		/// <param name="reuseTargetFrameworkEvaluation">False for item lists: a kept evaluation does not
		/// re-expand wildcards (ReevaluateIfNecessary only notices XML edits), so a file added to the
		/// project directory would stay invisible - to Solution Explorer, the language service and
		/// the fast up-to-date check alike. The kept evaluation is then forced to re-evaluate.
		/// Properties do not depend on globs and may reuse it as is.</param>
		ConfiguredProject OpenConfiguration(string configuration, string platform, string targetFramework = null, bool reuseTargetFrameworkEvaluation = true)
		{
			bool lockTaken = false;
			try {
				System.Threading.Monitor.Enter(this.SyncRoot, ref lockTaken);
				
				if (projectFile == null)
					throw new ObjectDisposedException("MSBuildBasedProject");
				
				if (configuration == null)
					configuration = this.ActiveConfiguration.Configuration;
				if (platform == null)
					platform = this.ActiveConfiguration.Platform;
				
				bool openCurrentConfiguration = string.IsNullOrEmpty(targetFramework)
					&& new ConfigurationAndPlatform(configuration, platform) == this.ActiveConfiguration;
				
				if (currentlyOpenProject != null && openCurrentConfiguration) {
					// use currently open project
					currentlyOpenProject.ReevaluateIfNecessary();
					return new ConfiguredProject(this, currentlyOpenProject, false);
				}
				
				// A single-target project asked for its own TargetFramework: that IS the active
				// evaluation. A second one with TargetFramework as a global property evaluated every
				// project twice and kept both - 176 MSBuild projects (~45 MB of items and metadata) for
				// OpenDevelop.Mvp's 87 (doc/technotes/fast-mode.md).
				if (!string.IsNullOrEmpty(targetFramework) && currentlyOpenProject != null
				    && new ConfigurationAndPlatform(configuration, platform) == this.ActiveConfiguration
				    && string.IsNullOrEmpty(currentlyOpenProject.GetPropertyValue("TargetFrameworks"))
				    && string.Equals(currentlyOpenProject.GetPropertyValue("TargetFramework"), targetFramework, StringComparison.OrdinalIgnoreCase)) {
					// Same rule as a kept TFM evaluation below: item lists must see added files.
					if (!reuseTargetFrameworkEvaluation && ProjectTreeChangedSince(currentlyOpenEvaluatedAt)) {
						currentlyOpenProject.MarkDirty();
						currentlyOpenEvaluatedAt = DateTime.UtcNow;
					}
					currentlyOpenProject.ReevaluateIfNecessary();
					return new ConfiguredProject(this, currentlyOpenProject, false);
				}

				// The active configuration with a pinned TargetFramework: reuse its evaluation.
				bool cacheTargetFramework = CacheTargetFrameworkEvaluations && !string.IsNullOrEmpty(targetFramework)
					&& new ConfigurationAndPlatform(configuration, platform) == this.ActiveConfiguration;
				string targetFrameworkKey = configuration + "|" + platform + "|" + targetFramework;
				if (cacheTargetFramework && targetFrameworkProjects.TryGetValue(targetFrameworkKey, out var cachedProject)) {
					// An item list must see files added since the evaluation was made, which only a
					// full re-evaluation re-expands. Re-evaluate the kept one: the collection refuses a
					// second project with the same global properties.
					if (!reuseTargetFrameworkEvaluation && ProjectTreeChangedSince(targetFrameworkEvaluatedAt.TryGetValue(targetFrameworkKey, out var evaluatedAt) ? evaluatedAt : DateTime.MinValue)) {
						cachedProject.MarkDirty();
						targetFrameworkEvaluatedAt[targetFrameworkKey] = DateTime.UtcNow;
					}
					cachedProject.ReevaluateIfNecessary();
					return new ConfiguredProject(this, cachedProject, false);
				}
				
				Dictionary<string, string> globalProps = CreateEvaluationGlobalProperties(configuration, platform, targetFramework);
				foreach (var property in ToolsetProperties)
					globalProps[property.Key] = property.Value;
				var evaluationStartedUtc = DateTime.UtcNow; // before: a file added mid-evaluation must count as newer
				MSBuild.Project project = null;
				// The solution loader may already have evaluated the active configuration in parallel,
				// off this thread (ProjectPreEvaluation); take it if it matches exactly.
				if (openCurrentConfiguration)
					project = ProjectPreEvaluation.Take(MSBuildProjectCollection, projectFile, globalProps, ref evaluationStartedUtc);
				if (project == null)
					project = MSBuildInternals.LoadProject(MSBuildProjectCollection, projectFile, globalProps);
				if (openCurrentConfiguration) {
					currentlyOpenProject = project;
					currentlyOpenEvaluatedAt = evaluationStartedUtc;
				}
				else if (cacheTargetFramework) {
					targetFrameworkProjects[targetFrameworkKey] = project;
					targetFrameworkEvaluatedAt[targetFrameworkKey] = evaluationStartedUtc;
				}
				return new ConfiguredProject(this, project, !openCurrentConfiguration && !cacheTargetFramework);
			} catch {
				// Leave lock only on exceptions.
				// If there's no exception, the lock will be left when the ConfiguredProject
				// is disposed.
				if (lockTaken)
					System.Threading.Monitor.Exit(this.SyncRoot);
				throw;
			}
		}
		
		sealed class ConfiguredProject : IDisposable
		{
			readonly MSBuildBasedProject p;
			readonly bool unloadProjectOnDispose;
			public readonly MSBuild.Project Project;
			
			internal ConfiguredProject(MSBuildBasedProject parent, MSBuild.Project project, bool unloadProjectOnDispose)
			{
				this.p = parent;
				this.Project = project;
				this.unloadProjectOnDispose = unloadProjectOnDispose;
			}
			
			public MSBuild.ProjectProperty GetNonImportedProperty(string name, out bool wasHiddenByImportedProperty)
			{
				wasHiddenByImportedProperty = false;
				var prop = Project.GetProperty(name);
				if (prop != null && prop.Xml != null) {
					if (prop.Xml.ContainingProject == p.projectFile || prop.Xml.ContainingProject == p.userProjectFile)
						return prop;
					else
						wasHiddenByImportedProperty = true;
				}
				return null;
			}
			
			public PropertyStorageLocations GetLocation(MSBuild.ProjectProperty prop)
			{
				var location = MSBuildInternals.GetLocationFromCondition(prop.Xml);
				if (prop.Xml.ContainingProject == p.userProjectFile)
					location |= PropertyStorageLocations.UserFile;
				return location;
			}
			
			public void Dispose()
			{
				try {
					if (unloadProjectOnDispose) {
						MSBuildInternals.UnloadProject(p.MSBuildProjectCollection, this.Project);
					}
				} finally {
					System.Threading.Monitor.Exit(p.SyncRoot);
				}
			}
		}
		
		/// <summary>
		/// Finds the <c>BuildProperty</c> object used to store <paramref name="propertyName"/>
		/// in the specified configuration/platform.
		/// </summary>
		/// 
		/// Warning: you need to lock(project.SyncRoot) around calls to GetAllProperties
		/// until you no longer need to access the BuildProperty objects!
		/// <param name="configuration">The configuration to use.</param>
		/// <param name="platform">The platform to use.</param>
		/// <param name="propertyName">The property to look for.</param>
		/// <param name="group">[Out], the property group in which the property was found</param>
		/// <param name="location">[Out], the storage location the condition of the property
		/// group was referring to</param>
		protected ProjectPropertyElement FindPropertyObject(string configuration, string platform,
		                                                    string propertyName,
		                                                    out ProjectPropertyGroupElement group,
		                                                    out PropertyStorageLocations location)
		{
			using (var c = OpenConfiguration(configuration, platform)) {
				bool wasHiddenByImportedProperty;
				var prop = c.GetNonImportedProperty(propertyName, out wasHiddenByImportedProperty);
				if (prop != null) {
					group = (ProjectPropertyGroupElement)prop.Xml.Parent;
					location = c.GetLocation(prop);
					return prop.Xml;
				} else {
					group = null;
					location = PropertyStorageLocations.Unknown;
					return null;
				}
			}
		}
		
		/// <summary>
		/// Gets the unevaluated value of any property with the name <paramref name="propertyName"/>
		/// </summary>
		/// <param name="configuration">Configuration filter. Only use properties from this
		/// configuration. Use <c>null</c> to allow properties from all configurations</param>
		/// <param name="platform">Platform filter. Only use properties from this platform.
		/// Use <c>null</c> to allow properties from all platforms.</param>
		/// <param name="propertyName">The name of the property</param>
		string GetAnyUnevaluatedPropertyValue(string configuration, string platform, string propertyName)
		{
			PropertyStorageLocations tmp;
			return GetAnyUnevaluatedPropertyValue(configuration, platform, propertyName, out tmp);
		}
		
		string GetAnyUnevaluatedPropertyValue(string configuration, string platform, string propertyName, out PropertyStorageLocations location)
		{
			// first try main project file, then try user project file
			ProjectPropertyElement p = GetAnyUnevaluatedProperty(projectFile, configuration, platform, propertyName, out location);
			if (p == null) {
				p = GetAnyUnevaluatedProperty(userProjectFile, configuration, platform, propertyName, out location);
				if (p != null)
					location |= PropertyStorageLocations.UserFile;
			}
			return p != null ? p.Value : null;
		}
		
		static ProjectPropertyElement GetAnyUnevaluatedProperty(ProjectRootElement project, string configuration, string platform, string propertyName, out PropertyStorageLocations location)
		{
			location = PropertyStorageLocations.Unknown;
			foreach (var g in project.PropertyGroups) {
				var property = g.Properties.FirstOrDefault(p => MSBuildInternals.PropertyNameComparer.Equals(p.Name, propertyName));
				if (property == null)
					continue;
				var configFromCondition = ConfigurationAndPlatform.FromCondition(g.Condition);
				string gConfiguration = configFromCondition.Configuration;
				string gPlatform = configFromCondition.Platform;
				StringComparer comparer = ConfigurationAndPlatform.ConfigurationNameComparer;
				if ((configuration == null || comparer.Equals(configuration, gConfiguration) || gConfiguration == null)
				    && (platform == null || comparer.Equals(platform, gPlatform) || gPlatform == null))
				{
					if (gConfiguration == null && gPlatform == null) {
						location = PropertyStorageLocations.Base;
					} else {
						location = 0;
						if (gConfiguration != null)
							location |= PropertyStorageLocations.ConfigurationSpecific;
						if (gPlatform != null)
							location |= PropertyStorageLocations.PlatformSpecific;
					};
					return property;
				}
			}
			return null;
		}
		
		/// <summary>
		/// Get all instances of the specified property.
		/// 
		/// Warning: you need to lock(project.SyncRoot) around calls to GetAllUnevaluatedProperties
		/// until you no longer need to access the ProjectPropertyElement objects!
		/// </summary>
		IEnumerable<ProjectPropertyElement> GetAllUnevaluatedProperties()
		{
			return projectFile.Properties.Concat(userProjectFile.Properties);
		}
		
		/// <summary>
		/// Changes all instances of a property in the project by applying a method to its unevaluated value.
		/// 
		/// The method will be called within a <code>lock (project.SyncRoot)</code> block.
		/// </summary>
		public void ChangeProperty(string propertyName, Func<string, string> method)
		{
			lock (this.SyncRoot) {
				foreach (ProjectPropertyElement p in GetAllUnevaluatedProperties()) {
					if (MSBuildInternals.PropertyNameComparer.Equals(p.Name, propertyName)) {
						p.Value = method(p.Value);
					}
				}
			}
		}
		#endregion
		
		#region SetProperty
		public event EventHandler<ProjectPropertyChangedEventArgs> PropertyChanged;
		
		protected virtual void OnPropertyChanged(ProjectPropertyChangedEventArgs e)
		{
			if (PropertyChanged != null) {
				PropertyChanged(this, e);
			}
		}
		
		/// <summary>
		/// Tries to find an existing property in all configurations/platforms.
		/// Used for getting the old storage location before changing it.
		/// </summary>
		PropertyStorageLocations FindExistingPropertyInAllConfigurations(string propertyName)
		{
			foreach (var g in projectFile.PropertyGroups) {
				if (g.Properties.Any(p => MSBuildInternals.PropertyNameComparer.Equals(p.Name, propertyName))) {
					return MSBuildInternals.GetLocationFromCondition(g.Condition);
				}
			}
			foreach (var g in userProjectFile.PropertyGroups) {
				if (g.Properties.Any(p => MSBuildInternals.PropertyNameComparer.Equals(p.Name, propertyName))) {
					return MSBuildInternals.GetLocationFromCondition(g.Condition)
						| PropertyStorageLocations.UserFile;
				}
			}
			return PropertyStorageLocations.Unknown;
		}
		
		/// <summary>
		/// Sets an MSBuild property in the active configuration and platform, keeping the
		/// old storage location.
		/// </summary>
		/// <param name="propertyName">The name of the property to set.</param>
		/// <param name="newValue">The new value of the property.
		/// Use <c>null</c> to remove the property.
		/// The value is treated as literal (special MSBuild-characters are escaped)</param>
		public void SetProperty(string propertyName, string newValue)
		{
			SetProperty(propertyName, newValue, true);
		}
		
		/// <summary>
		/// Sets an MSBuild property in the active configuration and platform, keeping the
		/// old storage location.
		/// </summary>
		/// <param name="propertyName">The name of the property to set.</param>
		/// <param name="newValue">The new value of the property.
		/// Use <c>null</c> to remove the property.</param>
		/// <param name="treatPropertyValueAsLiteral"><c>True</c> to treat the
		/// <paramref name="newValue"/> as literal (escape it before saving).
		/// </param>
		public void SetProperty(string propertyName, string newValue, bool treatPropertyValueAsLiteral)
		{
			SetProperty(ActiveConfiguration.Configuration, ActiveConfiguration.Platform, propertyName, newValue,
			            PropertyStorageLocations.Unchanged, treatPropertyValueAsLiteral);
		}
		
		/// <summary>
		/// Sets an MSBuild property.
		/// </summary>
		/// <param name="configuration">The configuration to change the property in.</param>
		/// <param name="platform">The platform to change the property in.</param>
		/// <param name="propertyName">The name of the property to set.</param>
		/// <param name="newValue">The new value of the property.
		/// Use <c>null</c> to remove the property.</param>
		/// <param name="location">The location to save the property in.
		/// Use PropertyStorageLocations.Unchanged to keep the old location.</param>
		/// <param name="treatPropertyValueAsLiteral"><c>True</c> to treat the
		/// <paramref name="newValue"/> as literal (escape it before saving).
		/// </param>
		public void SetProperty(string configuration, string platform,
		                        string propertyName, string newValue,
		                        PropertyStorageLocations location,
		                        bool treatPropertyValueAsLiteral)
		{
			ProjectPropertyChangedEventArgs args;
			lock (SyncRoot) {
				args = SetPropertyInternal(configuration, platform, propertyName, newValue, location, treatPropertyValueAsLiteral);
			}
			if (args.NewValue != args.OldValue || args.NewLocation != args.OldLocation) {
				OnPropertyChanged(args);
			}
		}
		
		ProjectPropertyChangedEventArgs SetPropertyInternal(string configuration, string platform,
		                                                    string propertyName, string newValue,
		                                                    PropertyStorageLocations location,
		                                                    bool treatPropertyValueAsLiteral)
		{
			PropertyStorageLocations oldLocation;
			ProjectPropertyGroupElement existingPropertyGroup;
			ProjectPropertyElement existingProperty = FindPropertyObject(configuration, platform,
			                                                             propertyName,
			                                                             out existingPropertyGroup,
			                                                             out oldLocation);
			// Try to get accurate oldLocation
			if (oldLocation == PropertyStorageLocations.Unknown) {
				oldLocation = FindExistingPropertyInAllConfigurations(propertyName);
				if (oldLocation == PropertyStorageLocations.Unknown) {
					oldLocation = PropertyStorageLocations.Base;
				}
			}
			// Set new location to old location if storage location should remain unchanged
			if (location == PropertyStorageLocations.Unchanged) {
				location = oldLocation;
			}
			// determine the insertion position for the property
			PropertyPosition propertyInsertionPosition;
			if (saveAfterImportsProperties.Contains(propertyName)) {
				propertyInsertionPosition = PropertyPosition.UseExistingOrCreateAfterLastImport;
			} else {
				propertyInsertionPosition = PropertyPosition.UseExistingOrCreateAfterLastPropertyGroup;
			}
			// get the project file where the property should be stored
			ProjectRootElement targetProject;
			if ((location & PropertyStorageLocations.UserFile) == PropertyStorageLocations.UserFile)
				targetProject = userProjectFile;
			else
				targetProject = projectFile;
			
			if (oldLocation != location) {
				// move existing properties to new location, then use the normal property
				// setting code at end of this method
				
				switch (location & PropertyStorageLocations.ConfigurationAndPlatformSpecific) {
					case 0:
						// Set base property - remove all previous copies of the property
						RemovePropertyCompletely(propertyName);
						break;
					case PropertyStorageLocations.ConfigurationSpecific:
						// Get any value usable as existing property value (once per configuration)
						Dictionary<string, string> oldValuesConf = new Dictionary<string, string>(ConfigurationAndPlatform.ConfigurationNameComparer);
						foreach (string conf in this.ConfigurationNames) {
							oldValuesConf[conf] = GetAnyUnevaluatedPropertyValue(conf, null, propertyName);
						}
						
						// Remove the property
						RemovePropertyCompletely(propertyName);
						
						// Recreate the property using the saved value
						foreach (KeyValuePair<string, string> pair in oldValuesConf) {
							if (pair.Value != null) {
								MSBuildSetProperty(targetProject, propertyName, pair.Value,
								                   ConfigurationAndPlatform.CreateCondition(pair.Key, null, location),
								                   propertyInsertionPosition,
								                   false);
							}
						}
						break;
					case PropertyStorageLocations.PlatformSpecific:
						// Get any value usable as existing property value (once per platform)
						Dictionary<string, string> oldValuesPlat = new Dictionary<string, string>(ConfigurationAndPlatform.ConfigurationNameComparer);
						foreach (string plat in this.PlatformNames) {
							oldValuesPlat[plat] = GetAnyUnevaluatedPropertyValue(null, plat, propertyName);
						}
						
						// Remove the property
						RemovePropertyCompletely(propertyName);
						
						// Recreate the property using the saved value
						foreach (KeyValuePair<string, string> pair in oldValuesPlat) {
							if (pair.Value != null) {
								MSBuildSetProperty(targetProject, propertyName, pair.Value,
								                   ConfigurationAndPlatform.CreateCondition(null, pair.Key, location),
								                   propertyInsertionPosition,
								                   false);
							}
						}
						break;
					case PropertyStorageLocations.ConfigurationAndPlatformSpecific:
						// Get any value usable as existing property value (once per configuration+platform)
						Dictionary<ConfigurationAndPlatform, string> oldValues = new Dictionary<ConfigurationAndPlatform, string>();
						foreach (string conf in this.ConfigurationNames) {
							foreach (string plat in this.PlatformNames) {
								oldValues[new ConfigurationAndPlatform(conf, plat)] = GetAnyUnevaluatedPropertyValue(conf, plat, propertyName);
							}
						}
						
						// Remove the property
						RemovePropertyCompletely(propertyName);
						
						// Recreate the property using the saved value
						foreach (KeyValuePair<ConfigurationAndPlatform, string> pair in oldValues) {
							if (pair.Value != null) {
								MSBuildSetProperty(targetProject, propertyName, pair.Value,
								                   ConfigurationAndPlatform.CreateCondition(pair.Key.Configuration, pair.Key.Platform, location),
								                   propertyInsertionPosition,
								                   false);
							}
						}
						break;
					default:
						throw new NotSupportedException();
				}
				
				// update existingProperty and existingPropertyGroup after the move operation
				PropertyStorageLocations tmpLocation;
				existingProperty = FindPropertyObject(configuration,
				                                      platform,
				                                      propertyName,
				                                      out existingPropertyGroup,
				                                      out tmpLocation);
			}
			ProjectPropertyChangedEventArgs args;
			args = new ProjectPropertyChangedEventArgs(propertyName);
			args.Configuration = configuration;
			args.Platform = platform;
			args.NewLocation = location;
			args.OldLocation = oldLocation;
			if (newValue != null) {
				args.NewValue = treatPropertyValueAsLiteral ? MSBuildInternals.Escape(newValue) : newValue;
			}
			
			if (existingPropertyGroup != null && existingProperty != null) {
				// update or delete existing property
				args.OldValue = existingProperty.Value;
				MSBuildSetProperty(targetProject, propertyName, newValue ?? "",
				                   existingPropertyGroup.Condition,
				                   propertyInsertionPosition,
				                   treatPropertyValueAsLiteral);
				if (newValue == null) {
					// delete existing property
					existingPropertyGroup.RemoveChild(existingProperty);
					
					if (existingPropertyGroup.Count == 0) {
						targetProject.RemoveChild(existingPropertyGroup);
					}
				}
			} else if (newValue != null) {
				// create new property
				MSBuildSetProperty(targetProject, propertyName, newValue,
				                   ConfigurationAndPlatform.CreateCondition(configuration, platform, location),
				                   propertyInsertionPosition,
				                   treatPropertyValueAsLiteral);
			}
			return args;
		}
		
		enum PropertyPosition
		{
			UseExistingOrCreateAfterLastPropertyGroup,
			UseExistingOrCreateAfterLastImport
		}
		
		/// <summary>
		/// Sets a property in one configuration, platform or combination (null: every one), or removes what the file says
		/// about it there when <paramref name="newValue"/> is null. Unlike <see cref="SetProperty(string, string, string, string, PropertyStorageLocations, bool)"/>
		/// this leaves what the file says for the others where and as it is.
		/// </summary>
		public void SetPropertyIn(string configuration, string platform, string propertyName, string newValue, bool userFile, bool treatPropertyValueAsLiteral)
		{
			var target = new ConfigurationAndPlatform(configuration, platform);
			PerformUpdateOnProjectFile(() => SetPropertyIn(userFile ? userProjectFile : projectFile, target, propertyName,
				newValue != null && treatPropertyValueAsLiteral ? MSBuildInternals.Escape(newValue) : newValue));
			OnPropertyChanged(new ProjectPropertyChangedEventArgs(propertyName) { Configuration = configuration, Platform = platform, NewValue = newValue });
		}

		/// <summary>As above, in one project file; the value is MSBuild syntax.</summary>
		public static void SetPropertyIn(ProjectRootElement root, ConfigurationAndPlatform target, string propertyName, string newValue)
		{
			var comparer = ConfigurationAndPlatform.ConfigurationNameComparer;
			// Every property group whose condition the target's configurations all meet, or that is for some of them only.
			static bool Covers(ConfigurationAndPlatform outer, ConfigurationAndPlatform inner, StringComparer comparer)
				=> (outer.Configuration == null || comparer.Equals(outer.Configuration, inner.Configuration)) && (outer.Platform == null || comparer.Equals(outer.Platform, inner.Platform));
			ProjectPropertyGroupElement own = null;
			bool overridden = false;
			foreach (var group in root.PropertyGroups.ToArray()) {
				var of = ConfigurationAndPlatform.FromCondition(group.Condition);
				if (of.Configuration == null && of.Platform == null && !string.IsNullOrEmpty(group.Condition))
					continue; // a condition about something else
				bool same = of == target;
				var properties = group.Properties.Where(p => string.IsNullOrEmpty(p.Condition) && MSBuildInternals.PropertyNameComparer.Equals(p.Name, propertyName)).ToArray();
				if (same) {
					own = group;
					overridden = false;
				}
				if (properties.Length == 0)
					continue;
				if (Covers(target, of, comparer)) {
					// The target itself, or a part of it: the new value is set once, for the whole target.
					foreach (var property in properties)
						group.RemoveChild(property);
					if (group.Count == 0 && (!same || newValue == null)) {
						root.RemoveChild(group);
						if (same)
							own = null;
					}
				} else if (own != null && (Covers(of, target, comparer) || Overlaps(of, target, comparer))) {
					overridden = true; // a later value for all would win
				}
			}
			if (newValue == null)
				return;
			if (own == null || overridden) {
				own = root.AddPropertyGroup();
				own.Condition = ConfigurationAndPlatform.CreateCondition(target.Configuration, target.Platform,
					(target.Configuration != null ? PropertyStorageLocations.ConfigurationSpecific : 0) | (target.Platform != null ? PropertyStorageLocations.PlatformSpecific : 0));
			}
			own.AddProperty(propertyName, newValue);
		}

		// One names a configuration only, the other a platform only.
		static bool Overlaps(ConfigurationAndPlatform a, ConfigurationAndPlatform b, StringComparer comparer)
			=> (a.Configuration == null || b.Configuration == null || comparer.Equals(a.Configuration, b.Configuration))
				&& (a.Platform == null || b.Platform == null || comparer.Equals(a.Platform, b.Platform));

		void MSBuildSetProperty(ProjectRootElement targetProject, string propertyName, string newValue,
		                        string groupCondition, PropertyPosition position,
		                        bool treatPropertyValueAsLiteral)
		{
			if (treatPropertyValueAsLiteral)
				newValue = MSBuildInternals.Escape(newValue);
			if (groupCondition == null) {
				// MSBuild uses an empty string when there's no condition, so we need to do the same
				// for the comparison to succeed.
				groupCondition = string.Empty;
			}
			foreach (var propertyGroup in targetProject.PropertyGroups) {
				if (propertyGroup.Condition == groupCondition) {
					foreach (var property in propertyGroup.Properties.ToList()) {
						if (MSBuildInternals.PropertyNameComparer.Equals(property.Name, propertyName)) {
							property.Value = newValue;
							return;
						}
					}
				}
			}
			
			var matchedPropertyGroup = FindPropertyGroup(targetProject, groupCondition, position);
			if (matchedPropertyGroup != null) {
				matchedPropertyGroup.AddProperty(propertyName, newValue);
				return;
			}
			
			var newGroup = AddNewPropertyGroup(targetProject, position);
			newGroup.Condition = groupCondition;
			newGroup.AddProperty(propertyName, newValue);
		}
		
		ProjectPropertyGroupElement FindPropertyGroup(ProjectRootElement targetProject, string groupCondition, PropertyPosition position)
		{
			ProjectPropertyGroupElement matchedPropertyGroup = null;
			foreach (var projectItem in targetProject.Children) {
				ProjectPropertyGroupElement propertyGroup = projectItem as ProjectPropertyGroupElement;
				if (propertyGroup != null) {
					if (propertyGroup.Condition == groupCondition) {
						matchedPropertyGroup = propertyGroup;
						if (position != PropertyPosition.UseExistingOrCreateAfterLastImport) {
							return matchedPropertyGroup;
						}
					}
				}
				if (position == PropertyPosition.UseExistingOrCreateAfterLastImport) {
					if (projectItem is ProjectImportElement) {
						matchedPropertyGroup = null;
					}
				}
			}
			return matchedPropertyGroup;
		}
		
		ProjectPropertyGroupElement AddNewPropertyGroup(ProjectRootElement targetProject, PropertyPosition position)
		{
			if (position == PropertyPosition.UseExistingOrCreateAfterLastImport) {
				var propertyGroup = targetProject.CreatePropertyGroupElement();
				targetProject.AppendChild(propertyGroup);
				return propertyGroup;
			}
			return targetProject.AddPropertyGroup();
		}
		
		/// <summary>
		/// Removes the property from all configurations and platforms.
		/// </summary>
		void RemovePropertyCompletely(string propertyName)
		{
			RemovePropertyCompletely(projectFile, propertyName);
			RemovePropertyCompletely(userProjectFile, propertyName);
		}
		
		static void RemovePropertyCompletely(ProjectRootElement project, string propertyName)
		{
			foreach (var propertyGroup in project.PropertyGroups.ToList()) {
				bool propertyRemoved = false;
				foreach (var property in propertyGroup.Properties.ToList()) {
					if (MSBuildInternals.PropertyNameComparer.Equals(property.Name, propertyName)) {
						propertyGroup.RemoveChild(property);
						propertyRemoved = true;
					}
				}
				if (propertyRemoved && propertyGroup.Children.Count == 0)
					project.RemoveChild(propertyGroup);
			}
		}
		#endregion
		
		#region Item management
		class ProjectItemCollection : IMutableModelCollection<ProjectItem>
		{
			readonly MSBuildBasedProject project;
			
			public ProjectItemCollection(MSBuildBasedProject project)
			{
				this.project = project;
			}
			
			public IReadOnlyCollection<ProjectItem> CreateSnapshot()
			{
				IReadOnlyCollection<ProjectItem> c = project.itemsReadOnly;
				if (c == null) {
					lock (project.SyncRoot) {
						project.itemsReadOnly = c = project.items.ToArray();
					}
				}
				return c;
			}
			
			public event ModelCollectionChangedEventHandler<ProjectItem> CollectionChanged = delegate {};
			
			public int Count {
				get { return CreateSnapshot().Count; }
			}
			
			bool ICollection<ProjectItem>.IsReadOnly {
				get { return false; }
			}
			
			void IMutableModelCollection<ProjectItem>.AddRange(IEnumerable<ProjectItem> items)
			{
				var newItems = items.ToList();
				lock (project.SyncRoot) {
					foreach (var item in newItems)
						project.AddProjectItem(item);
				}
				CollectionChanged(EmptyList<ProjectItem>.Instance, newItems);
			}
			
			int IMutableModelCollection<ProjectItem>.RemoveAll(Predicate<ProjectItem> predicate)
			{
				List<ProjectItem> removed = new List<ProjectItem>();
				foreach (var item in CreateSnapshot()) {
					if (predicate(item)) {
						if (project.RemoveProjectItem(item))
							removed.Add(item);
					}
				}
				CollectionChanged(removed, EmptyList<ProjectItem>.Instance);
				return removed.Count;
			}
			
			IDisposable IMutableModelCollection<ProjectItem>.BatchUpdate()
			{
				return null; // not supported
			}
			
			IEnumerator<ProjectItem> IEnumerable<ProjectItem>.GetEnumerator()
			{
				return CreateSnapshot().GetEnumerator();
			}
			
			System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
			{
				return CreateSnapshot().GetEnumerator();
			}
			
			void ICollection<ProjectItem>.Add(ProjectItem item)
			{
				project.AddProjectItem(item);
				CollectionChanged(EmptyList<ProjectItem>.Instance, new[] { item });
			}
			
			void ICollection<ProjectItem>.Clear()
			{
				throw new NotImplementedException();
			}
			
			bool ICollection<ProjectItem>.Contains(ProjectItem item)
			{
				return CreateSnapshot().Contains(item);
			}
			
			void ICollection<ProjectItem>.CopyTo(ProjectItem[] array, int arrayIndex)
			{
				foreach (var item in CreateSnapshot())
					array[arrayIndex++] = item;
			}
			
			bool ICollection<ProjectItem>.Remove(ProjectItem item)
			{
				if (project.RemoveProjectItem(item)) {
					CollectionChanged(new[] { item }, EmptyList<ProjectItem>.Instance);
					return true;
				}
				return false;
			}
		}
		
		readonly List<ProjectItem> items = new List<ProjectItem>();
		volatile IReadOnlyCollection<ProjectItem> itemsReadOnly;
		readonly ProjectItemCollection itemsCollection;
		volatile IReadOnlyCollection<ItemType> availableFileItemTypes = ItemType.DefaultFileItems;
		
		public override IMutableModelCollection<ProjectItem> Items {
			get { return itemsCollection; }
		}
		
		/// <summary>
		/// Gets the list of available file item types. This member is thread-safe.
		/// </summary>
		public override IReadOnlyCollection<ItemType> AvailableFileItemTypes {
			get {
				return availableFileItemTypes;
			}
		}
		
		/// <summary>
		/// Whether files that appeared in or left the project directory changed what the project's wildcards include, so that
		/// <see cref="CreateItemsListFromMSBuild"/> is needed. This method is thread-safe; it may evaluate the project, which
		/// the main thread then need not do.
		/// </summary>
		internal bool AreWildcardItemsOutOfDate()
		{
			using (var c = OpenCurrentConfiguration()) {
				if (c.Project == currentlyOpenProject && ProjectTreeChangedSince(currentlyOpenEvaluatedAt)) {
					currentlyOpenEvaluatedAt = DateTime.UtcNow;
					c.Project.MarkDirty();
					c.Project.ReevaluateIfNecessary();
				}
				static (string, string) Key(string itemType, string include) => (itemType, include.Replace('\\', '/'));
				if (IsForSeveralFrameworks(c.Project)) {
					var known = filesOfFrameworks;
					filesOfFrameworks = ProjectTargetFrameworkService.GetTargetFrameworks(this)
						.SelectMany(framework => EvaluateFiles(framework, item => (framework, item.ItemType, item.EvaluatedInclude))).ToHashSet();
					if (known == null || !known.SetEquals(filesOfFrameworks))
						return true;
				}
				return !items.Select(item => Key(item.ItemType.ItemName, item.Include)).ToHashSet()
					.SetEquals(c.Project.AllEvaluatedItems.Select(item => Key(item.ItemType, item.EvaluatedInclude)));
			}
		}

		HashSet<(string Framework, string ItemType, string Include)> filesOfFrameworks; // as the last change in the folder left them

		// The SDK includes the files of the project directory only where TargetFramework is set: a project with several frameworks,
		// which is evaluated without one, has none of them among its items.
		static bool IsForSeveralFrameworks(MSBuild.Project project)
			=> !string.IsNullOrEmpty(project.GetPropertyValue("TargetFrameworks")) && string.IsNullOrEmpty(project.GetPropertyValue("TargetFramework"));

		protected override IReadOnlyList<FileProjectItem> GetFilesOfFrameworks(bool active)
		{
			using (var c = OpenCurrentConfiguration()) {
				if (!IsForSeveralFrameworks(c.Project))
					return Array.Empty<FileProjectItem>();
			}
			string activeFramework = ProjectTargetFrameworkService.GetActiveTargetFramework(this);
			return (active ? new[] { activeFramework } : ProjectTargetFrameworkService.GetTargetFrameworks(this).Where(framework => framework != activeFramework))
				.SelectMany(framework => EvaluateFiles(framework, item => CreateProjectItem(new MSBuildItemWrapper(this, item)))).OfType<FileProjectItem>().ToArray();
		}

		T[] EvaluateFiles<T>(string framework, Func<MSBuild.ProjectItem, T> select)
		{
			var fileTypes = availableFileItemTypes.Select(type => type.ItemName).ToHashSet(MSBuildInternals.PropertyNameComparer);
			using (var c = OpenConfiguration(null, null, framework, reuseTargetFrameworkEvaluation: false))
				return c.Project.AllEvaluatedItems.Where(item => fileTypes.Contains(item.ItemType)).Select(select).ToArray();
		}

		static readonly ItemType[] wpfFileItems = new[] { "ApplicationDefinition", "Page", "Resource", "SplashScreen", "DesignData", "DesignDataWithDesignTimeCreatableTypes" }
			.Select(name => new ItemType(name)).ToArray();

		/// <summary>
		/// re-creates the list of project items and the list of available item types
		/// </summary>
		internal void CreateItemsListFromMSBuild()
		{
			ThreadAffinity.VerifyAccess();
			
			using (var c = OpenCurrentConfiguration()) {
				foreach (ProjectItem item in items) {
					item.Dispose();
				}
				items.Clear();
				itemsReadOnly = null; // remove readonly variant of item list - will regenerate on next Items call
				
				List<ItemType> availableFileItemTypes = new List<ItemType>();
				availableFileItemTypes.AddRange(ItemType.DefaultFileItems);
				foreach (var item in c.Project.GetItems("AvailableItemName")) {
					availableFileItemTypes.Add(new ItemType(item.EvaluatedInclude));
				}
				// The targets of WPF name these only to Visual Studio (BuildingInsideVisualStudio), which this evaluation is not.
				if (string.Equals(c.Project.GetPropertyValue("UseWPF"), "true", StringComparison.OrdinalIgnoreCase))
					availableFileItemTypes.AddRange(wpfFileItems);
				this.availableFileItemTypes = availableFileItemTypes.Distinct().OrderBy(i => i.ItemName).ToArray();
				
				foreach (var item in c.Project.AllEvaluatedItems) {
					// Note: used to skip item.IsImported items here. That worked for legacy
					// full-framework csproj (whose Compile items always live in the main file),
					// but SDK-style csproj declare NO items of their own - the implicit Compile/
					// EmbeddedResource/None globs are defined entirely inside the imported
					// Microsoft.NET.Sdk targets, so every one of them has IsImported == true.
					// Skipping them left SDK-style projects with zero visible files.
					items.Add(CreateProjectItem(new MSBuildItemWrapper(this, item)));
				}
				
				ClearFindFileCache();
				// TODO: raise the CollectionChanged event with the appropriate arguments
			}
			
			// refresh project browser to make sure references and other project items are still valid
			// after TargetFramework or other properties changed. Fixes SD-1876
			if (!isLoading)
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new ProjectTreeChangedMessageEventArgs(this));
		}
		
		void AddProjectItem(ProjectItem item)
		{
			if (item == null)
				throw new ArgumentNullException("item");
			if (item.Project != this)
				throw new ArgumentException("item does not belong to this project", "item");
			if (item.IsAddedToProject)
				throw new ArgumentException("item is already added to project", "item");
			
			ThreadAffinity.VerifyAccess();
			using (var c = OpenCurrentConfiguration()) {
				items.Add(item);
				itemsReadOnly = null; // remove readonly variant of item list - will regenerate on next Items call
				
				string newInclude = item.TreatIncludeAsLiteral ? MSBuildInternals.Escape(item.Include) : item.Include;
				var newMetadata = new Dictionary<string, string>(MSBuildInternals.PropertyNameComparer);
				foreach (string name in item.MetadataNames) {
					newMetadata[name] = item.GetMetadata(name);
				}
				var newItems = c.Project.AddItem(item.ItemType.ItemName, newInclude, newMetadata);
				if (newItems.Count != 1)
					throw new InvalidOperationException("expected one new item, but got " + newItems.Count);
				item.BuildItem = new MSBuildItemWrapper((MSBuildBasedProject)item.Project, newItems[0]);
				Debug.Assert(item.IsAddedToProject);
			}
			IProjectServiceRaiseEvents re = SD.GetService<IProjectServiceRaiseEvents>();
			if (re != null)
				re.RaiseProjectItemAdded(new ProjectItemEventArgs(this, item));
		}
		
		bool RemoveProjectItem(ProjectItem item)
		{
			if (item == null)
				throw new ArgumentNullException("item");
			if (item.Project != this)
				throw new ArgumentException("item does not belong to this project", "item");
			if (!item.IsAddedToProject)
				return false;
			MSBuildItemWrapper backend = (MSBuildItemWrapper)item.BuildItem;
			
			using (var c = OpenCurrentConfiguration()) {
				if (items.Remove(item) || backend.MSBuildItem.Project != c.Project) { // the latter: a file of a framework (GetFilesOfFrameworks)
					itemsReadOnly = null; // remove readonly variant of item list - will regenerate on next Items call
					var msbuildItem = backend.MSBuildItem;
					if (msbuildItem.IsImported || msbuildItem.Xml.Include.IndexOfAny(new[] { '*', '?' }) >= 0) {
						// A wildcard (an SDK's default globs, say) includes it: removing that item would rewrite or
						// fail on the glob, so exclude the one file with a Remove item, as VS's project system does.
						// Not for a file that is deleted: the wildcard finds it no more, and it must find a new one of that name.
						if (item is not FileProjectItem file || File.Exists(file.FileName)) {
							var root = c.Project.Xml;
							var exclusion = root.CreateItemElement(msbuildItem.ItemType);
							exclusion.Remove = MSBuild.ProjectCollection.Escape(msbuildItem.EvaluatedInclude);
							root.AddItemGroup().AppendChild(exclusion);
						}
						c.Project.MarkDirty();
					} else {
						msbuildItem.Project.RemoveItem(msbuildItem);
					}
					item.BuildItem = null; // make the item free again
				} else {
					throw new InvalidOperationException("Expected that the item is added to this project!");
				}
			}
			IProjectServiceRaiseEvents re = SD.GetService<IProjectServiceRaiseEvents>();
			if (re != null)
				re.RaiseProjectItemRemoved(new ProjectItemEventArgs(this, item));
			return true;
		}
		#endregion
		
		#region Item metadata and shared projects
		/// <summary>
		/// Gives a file another build action, as Visual Studio writes it: a file that a wildcard or an imported file brings is taken
		/// out of its item type with a <c>Remove</c> element and included anew; going back takes these lines out again. What the
		/// project file says about the file goes with it. The list of items is created again.
		/// </summary>
		public void SetItemType(ProjectItem item, ItemType itemType)
		{
			var buildItem = ((MSBuildItemWrapper)item.BuildItem).MSBuildItem;
			// Before the update unloads it. Only the item of a project with several frameworks has one.
			buildItem.Project.GlobalProperties.TryGetValue("TargetFramework", out string framework);
			PerformUpdateOnProjectFile(() => {
				SetItemType(projectFile, buildItem, itemType.ItemName, () => {
					UnloadCurrentlyOpenProject();
					using (var c = OpenConfiguration(null, null, framework))
						return c.Project;
				});
				UnloadCurrentlyOpenProject();
			});
		}

		internal static void SetItemType(ProjectRootElement root, MSBuild.ProjectItem item, string itemType, Func<MSBuild.Project> evaluate)
		{
			if (item.ItemType == itemType)
				return;
			string oldType = item.ItemType, include = item.EvaluatedInclude;
			var sources = GetSources(root, item);
			var exclusions = root.Items.Where(i => i.ItemType == itemType && IsUnconditional(i) && i.Remove.Split(';').Any(path => IsSamePath(path.Trim(), include))).ToArray();
			bool isIncluded = sources.Contains(item.Xml);
			if (isIncluded && (exclusions.Length == 0 || !IsUnconditional(item.Xml))) {
				foreach (var source in sources)
					source.ItemType = itemType;
				return;
			}
			var metadata = sources.SelectMany(source => source.Metadata).Select(m => (m.Name, m.Value, m.Condition)).ToArray();
			foreach (var source in sources)
				RemoveWithEmptyGroup(source);
			foreach (var old in exclusions) {
				string others = string.Join(";", old.Remove.Split(';').Where(path => !IsSamePath(path.Trim(), include)));
				if (string.IsNullOrWhiteSpace(others))
					RemoveWithEmptyGroup(old);
				else
					old.Remove = others;
			}

			var project = evaluate();
			bool IsThere(string type) => project.GetItems(type).Any(i => IsSamePath(MSBuildInternals.Escape(i.EvaluatedInclude), include));
			bool isExcluded = IsThere(oldType), comesBack = IsThere(itemType);
			if (!isExcluded && comesBack && metadata.Length == 0)
				return;
			var group = root.AddItemGroup();
			ProjectItemElement exclusion = null;
			if (isExcluded) {
				exclusion = root.CreateItemElement(oldType);
				exclusion.Remove = MSBuildInternals.Escape(include);
				group.AppendChild(exclusion);
			}
			ProjectItemElement element = null;
			if (!comesBack) {
				element = group.AddItem(itemType, MSBuildInternals.Escape(include));
			} else if (metadata.Length > 0) {
				element = root.CreateItemElement(itemType);
				element.Update = MSBuildInternals.Escape(include);
				group.AppendChild(element);
			}
			foreach (var (name, value, condition) in metadata)
				element.AddMetadata(name, value).Condition = condition;
			if (exclusion != null) {
				// Targets that add the file after the project file do not see the exclusion, as OpenAvalon.Sdk does with pictures as Resource.
				project = evaluate();
				if (IsThere(oldType))
					RemoveWithEmptyGroup(exclusion);
			}
		}

		static bool IsUnconditional(ProjectItemElement item) => string.IsNullOrEmpty(item.Condition) && string.IsNullOrEmpty(item.Parent.Condition);

		static bool IsSamePath(string escapedPath, string include)
			=> string.Equals(MSBuild.ProjectCollection.Unescape(escapedPath).Replace('\\', '/'), include.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

		static void RemoveWithEmptyGroup(ProjectItemElement item)
		{
			var group = item.Parent;
			group.RemoveChild(item);
			if (group.Count == 0)
				group.Parent.RemoveChild(group);
		}

		/// <summary>The elements of the project file that are about this file alone: the one that includes it, and those that update it.</summary>
		static List<ProjectItemElement> GetSources(ProjectRootElement root, MSBuild.ProjectItem item)
		{
			var sources = new List<ProjectItemElement>();
			if (item.Xml.ContainingProject == root && item.Xml.Include.IndexOfAny(new[] { '*', '?', ';', '$', '@' }) < 0)
				sources.Add(item.Xml);
			sources.AddRange(root.Items.Where(i => i.ItemType == item.ItemType && IsUnconditional(i) && !string.IsNullOrEmpty(i.Update) && IsSamePath(i.Update, item.EvaluatedInclude)));
			return sources;
		}

		/// <summary>
		/// Sets metadata of an item in the project file, or removes what the project file says about it (null). An item that
		/// a wildcard or an imported file brings gets an <c>Update</c> element. The list of items is created again.
		/// </summary>
		public void SetItemMetadata(ProjectItem item, string name, string value)
		{
			PerformUpdateOnProjectFile(() => SetItemMetadata(projectFile, ((MSBuildItemWrapper)item.BuildItem).MSBuildItem, name, value));
		}

		/// <summary>
		/// Sets metadata of an item as <see cref="SetItemMetadata(ProjectItem, string, string)"/> does, but the project file says
		/// nothing about a value that the item has without it. An item without the metadata has <paramref name="defaultValue"/>.
		/// </summary>
		public void SetItemMetadata(ProjectItem item, string name, string value, string defaultValue)
		{
			PerformUpdateOnProjectFile(() => SetItemMetadata(projectFile, ((MSBuildItemWrapper)item.BuildItem).MSBuildItem, name, value, defaultValue));
		}

		internal static void SetItemMetadata(ProjectRootElement root, MSBuild.ProjectItem item, string name, string value, string defaultValue)
		{
			var sources = GetSources(root, item);
			var inherited = item.GetMetadata(name);
			while (inherited != null && inherited.Xml.Parent is ProjectItemElement source && sources.Contains(source))
				inherited = inherited.Predecessor;
			string OrDefault(string text) => string.IsNullOrEmpty(text) ? defaultValue : text;
			bool isInherited = string.Equals(OrDefault(inherited?.EvaluatedValue), OrDefault(value), StringComparison.OrdinalIgnoreCase);
			SetItemMetadata(root, item, name, isInherited ? null : value ?? "");
		}

		static void SetItemMetadata(ProjectRootElement root, MSBuild.ProjectItem item, string name, string value)
		{
			var sources = GetSources(root, item);
			foreach (var source in sources) {
				foreach (var metadata in source.Metadata.Where(m => MSBuildInternals.PropertyNameComparer.Equals(m.Name, name)).ToArray())
					source.RemoveChild(metadata);
			}
			if (value != null) {
				// The last one wins.
				if (sources.Count == 0) {
					var update = root.CreateItemElement(item.ItemType);
					update.Update = MSBuildInternals.Escape(item.EvaluatedInclude);
					root.AddItemGroup().AppendChild(update);
					sources.Add(update);
				}
				sources[^1].AddMetadata(name, MSBuildInternals.Escape(value));
			} else {
				foreach (var empty in sources.Where(s => !string.IsNullOrEmpty(s.Update) && s.Metadata.Count == 0))
					RemoveWithEmptyGroup(empty);
			}
		}

		/// <summary>
		/// Files were renamed or moved, and the items with their paths follow already. This changes what else names them: the
		/// DependentUpon of items, and the <c>Update</c> elements of files that a wildcard brings. A new path of null is a deleted
		/// file. An item does not depend any more on a file that is gone or in another folder.
		/// </summary>
		public void FollowRenamedFiles(IReadOnlyList<(string OldPath, string NewPath)> files)
		{
			PerformUpdateOnProjectFile(() => FollowRenamedFiles(projectFile, Directory, files));
		}

		internal static void FollowRenamedFiles(ProjectRootElement root, string directory, IReadOnlyList<(string OldPath, string NewPath)> files)
		{
			static string FullPath(string directory, string path) => Path.GetFullPath(Path.Combine(directory, MSBuild.ProjectCollection.Unescape(path).Replace('\\', Path.DirectorySeparatorChar)));
			static bool IsSameFolder(string path, string otherPath) => FileUtility.IsEqualFileName(Path.GetDirectoryName(path), Path.GetDirectoryName(otherPath));
			static string WithName(string path, string newPath) => path.Substring(0, path.LastIndexOfAny(new[] { '\\', '/' }) + 1) + MSBuildInternals.Escape(Path.GetFileName(newPath));
			foreach (var item in root.Items) {
				string include = string.IsNullOrEmpty(item.Update) ? item.Include : item.Update;
				if (string.IsNullOrEmpty(include) || include.IndexOfAny(new[] { '*', '?', ';', '$', '@' }) >= 0)
					continue;
				string itemPath = FullPath(directory, include), oldItemPath = itemPath;
				foreach (var (oldPath, newPath) in files) {
					if (newPath == null)
						continue;
					if (string.IsNullOrEmpty(item.Update) ? FileUtility.IsEqualFileName(itemPath, newPath) : FileUtility.IsEqualFileName(itemPath, oldPath)) {
						(oldItemPath, itemPath) = (oldPath, newPath);
						if (!string.IsNullOrEmpty(item.Update))
							item.Update = IsSameFolder(oldPath, newPath) ? WithName(include, newPath) : MSBuildInternals.Escape(FileUtility.GetRelativePath(directory, newPath));
						break;
					}
				}
				var dependentUpon = item.Metadata.FirstOrDefault(m => MSBuildInternals.PropertyNameComparer.Equals(m.Name, "DependentUpon") && m.Value.Length > 0 && m.Value.IndexOf('$') < 0 && m.Value.IndexOf('%') < 0);
				if (dependentUpon == null)
					continue;
				string oldParentPath = FullPath(Path.GetDirectoryName(oldItemPath), dependentUpon.Value), parentPath = oldParentPath;
				foreach (var (oldPath, newPath) in files) {
					if (FileUtility.IsEqualFileName(oldParentPath, oldPath)) {
						parentPath = newPath;
						break;
					}
				}
				if (parentPath == null || !IsSameFolder(itemPath, parentPath) && !(IsSameFolder(oldItemPath, itemPath) && IsSameFolder(oldParentPath, parentPath)))
					item.RemoveChild(dependentUpon);
				else if (parentPath != oldParentPath && Path.GetFileName(parentPath) != Path.GetFileName(oldParentPath))
					dependentUpon.Value = WithName(dependentUpon.Value, parentPath);
			}
		}

		/// <summary>
		/// Takes back what excluded files from the project (see <see cref="RemoveProjectItem"/>), and reads the items again, so that
		/// the wildcards of an SDK-style project find the files.
		/// </summary>
		public void FindFilesAgain(IEnumerable<string> files)
		{
			PerformUpdateOnProjectFile(() => TakeBackExclusions(projectFile, Directory, files.ToArray()));
		}

		internal static void TakeBackExclusions(ProjectRootElement root, string directory, IReadOnlyList<string> files)
		{
			bool IsOneOf(string path) => path.IndexOfAny(new[] { '*', '?', '$', '@' }) < 0
				&& files.Any(file => FileUtility.IsEqualFileName(file, Path.GetFullPath(Path.Combine(directory, MSBuild.ProjectCollection.Unescape(path.Trim()).Replace('\\', Path.DirectorySeparatorChar)))));
			foreach (var item in root.Items.Where(item => item.Remove.Length > 0 && string.IsNullOrEmpty(item.Condition) && string.IsNullOrEmpty(item.Parent.Condition) && item.Parent.Parent == root).ToArray()) {
				var paths = item.Remove.Split(';');
				var kept = paths.Where(path => !IsOneOf(path)).ToArray();
				if (kept.Length == paths.Length)
					continue;
				var group = item.Parent;
				if (kept.Any(path => !string.IsNullOrWhiteSpace(path)))
					item.Remove = string.Join(";", kept);
				else
					group.RemoveChild(item);
				if (group.Count == 0)
					root.RemoveChild(group);
			}
		}

		/// <summary>
		/// Where the order of the files is that of compiling, new ones go above the first file of their folder, as Visual Studio puts
		/// them, or of the folder around it when it has none. MSBuild has sorted them in by name.
		/// </summary>
		public void PlaceAddedFiles(IReadOnlyList<string> files)
		{
			PerformUpdateOnProjectFile(() => PlaceAddedFiles(projectFile, Directory, files));
		}

		internal static void PlaceAddedFiles(ProjectRootElement root, string directory, IReadOnlyList<string> files)
		{
			var items = GetCompileElements(root, directory);
			var added = files.SelectMany(file => items.Where(item => FileUtility.IsEqualFileName(item.Path, file))).Select(item => item.Element).ToList();
			items.RemoveAll(item => added.Contains(item.Element));
			ProjectItemElement first = null;
			for (string folder = files.Select(Path.GetDirectoryName).MinBy(path => path.Length); first == null && folder != null && FileUtility.IsBaseDirectory(directory, folder); folder = Path.GetDirectoryName(folder))
				first = items.FirstOrDefault(item => FileUtility.IsBaseDirectory(folder, item.Path)).Element;
			if (first == null)
				return;
			foreach (var item in added)
				MoveElement(item, first, after: false);
		}

		/// <summary>Moves a file up or down in the order of compiling, past the file or folder that stands next to it in its folder.</summary>
		public void MoveFileInOrder(string file, bool up)
		{
			PerformUpdateOnProjectFile(() => MoveFileInOrder(projectFile, Directory, file, up));
		}

		internal static void MoveFileInOrder(ProjectRootElement root, string directory, string file, bool up)
		{
			var items = GetCompileElements(root, directory);
			var moved = items.FirstOrDefault(item => FileUtility.IsEqualFileName(item.Path, file)).Element;
			if (moved == null)
				return;
			// Where the tree shows them: a linked file can stand in any folder.
			string ShownPath(ProjectItemElement item) => string.Join("/", (item.Metadata.FirstOrDefault(m => MSBuildInternals.PropertyNameComparer.Equals(m.Name, "Link"))?.Value ?? item.Include)
				.Split('\\', '/').Where(segment => segment != "."));
			string folder = ShownPath(moved);
			folder = folder.Substring(0, folder.LastIndexOf('/') + 1);
			// The files of a subfolder have the same name here.
			var siblings = items.Select(item => (item.Element, Shown: ShownPath(item.Element))).Where(item => item.Element == moved || item.Shown.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
				.Select(item => (item.Element, Name: item.Element == moved ? "" : item.Shown.Substring(folder.Length).Split('/')[0])).ToList();
			var names = siblings.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			int index = names.IndexOf("");
			ProjectItemElement FirstOf(string name) => siblings.First(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).Element;
			if (up && index > 0)
				MoveElement(moved, FirstOf(names[index - 1]), after: false);
			else if (!up && index + 2 < names.Count)
				MoveElement(moved, FirstOf(names[index + 2]), after: false);
			else if (!up && index + 1 < names.Count)
				MoveElement(moved, siblings[^1].Element, after: true);
		}

		/// <summary>The Compile items with a path of their own that are there in every configuration.</summary>
		static List<(ProjectItemElement Element, string Path)> GetCompileElements(ProjectRootElement root, string directory)
			=> root.Items.Where(item => item.ItemType == ItemType.Compile.ItemName && string.IsNullOrEmpty(item.Condition) && string.IsNullOrEmpty(item.Parent.Condition)
					&& item.Include.Length > 0 && item.Include.IndexOfAny(new[] { '*', '?', ';', '$', '@' }) < 0)
				.Select(item => (item, Path.GetFullPath(Path.Combine(directory, MSBuild.ProjectCollection.Unescape(item.Include).Replace('\\', Path.DirectorySeparatorChar))))).ToList();

		static void MoveElement(ProjectItemElement item, ProjectItemElement place, bool after)
		{
			var group = item.Parent;
			group.RemoveChild(item);
			if (after)
				place.Parent.InsertAfterChild(item, place);
			else
				place.Parent.InsertBeforeChild(item, place);
			if (group.Count == 0)
				group.Parent.RemoveChild(group);
		}

		const string SharedImportLabel = "Shared";

		/// <summary>The full paths of the .projitems files of the shared projects this project references.</summary>
		public IReadOnlyList<string> GetSharedProjects()
		{
			using (var c = OpenCurrentConfiguration()) {
				return c.Project.Imports.Where(i => i.ImportingElement?.ContainingProject == projectFile && i.ImportingElement.Label == SharedImportLabel
						&& i.ImportedProject.FullPath.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase))
					.Select(i => i.ImportedProject.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
			}
		}

		/// <summary>The file that includes an item: the project itself or one it imports.</summary>
		public static string GetDefiningFile(ProjectItem item) => (item.BuildItem as MSBuildItemWrapper)?.MSBuildItem.Xml?.ContainingProject.FullPath;

		public void AddSharedProject(string itemsFile)
		{
			PerformUpdateOnProjectFile(() => {
				string path = MSBuildInternals.Escape(FileUtility.GetRelativePath(Directory, itemsFile));
				var import = projectFile.AddImport(path);
				import.Label = SharedImportLabel;
				import.Condition = "Exists('" + path + "')";
			});
		}

		/// <summary>Removes the import of a shared project; false when the project file has none.</summary>
		public bool RemoveSharedProject(string itemsFile)
		{
			ProjectImportElement[] imports;
			using (var c = OpenCurrentConfiguration()) {
				imports = c.Project.Imports.Where(i => i.ImportingElement?.ContainingProject == projectFile && i.ImportingElement.Label == SharedImportLabel
					&& FileUtility.IsEqualFileName(i.ImportedProject.FullPath, itemsFile)).Select(i => i.ImportingElement).Distinct().ToArray();
			}
			if (imports.Length == 0)
				return false;
			PerformUpdateOnProjectFile(() => {
				foreach (var import in imports)
					import.Parent.RemoveChild(import);
			});
			return true;
		}
		#endregion

		#region Wrapped MSBuild Properties
		public override string AppDesignerFolder {
			get { return GetEvaluatedProperty("AppDesignerFolder"); }
			set { SetProperty("AppDesignerFolder", value); }
		}
		#endregion
		
		#region Building
		public override IEnumerable<IBuildable> GetBuildDependencies(ProjectBuildOptions buildOptions)
		{
			var result = base.GetBuildDependencies(buildOptions).ToList();
			foreach (ProjectItem item in GetItemsOfType(ItemType.ProjectReference)) {
				ProjectReferenceProjectItem prpi = item as ProjectReferenceProjectItem;
				if (prpi != null && prpi.ReferencedProject != null)
					result.Add(prpi.ReferencedProject);
			}
			return result;
		}
		
		/// <summary>
		/// Properties the project's imports need and the .NET SDK does not set, such as the VCTargetsPath of C++ projects. They
		/// apply to this project's evaluation, and to a restore of the solution as environment variables.
		/// </summary>
		public virtual IReadOnlyDictionary<string, string> ToolsetProperties {
			get { return System.Collections.Immutable.ImmutableDictionary<string, string>.Empty; }
		}

		/// <summary>
		/// Whether the .NET SDK builds this project. A project that answers false overrides <see cref="BuildProjectAsync"/>, and stays
		/// out of the shared build of a solution's projects, as do the projects that refer to it.
		/// </summary>
		public virtual bool IsBuiltByDotNet {
			get { return true; }
		}

		/// <summary>
		/// The project whose tools build this one: this one, or one it refers to directly or through others, when the .NET SDK does not
		/// build it, because a build evaluates the projects it refers to as well. Null when the .NET SDK builds this project.
		/// </summary>
		public MSBuildBasedProject ToolsetProject {
			get {
				if (!IsBuiltByDotNet)
					return this;
				if (ParentSolution is not { } solution || solution.Projects.OfType<MSBuildBasedProject>().All(p => p.IsBuiltByDotNet))
					return null;
				var seen = new HashSet<IProject> { this };
				var open = new Queue<IProject>(seen);
				while (open.TryDequeue(out var project)) {
					if (project is MSBuildBasedProject { IsBuiltByDotNet: false } other)
						return other;
					foreach (var reference in project.GetItemsOfType(ItemType.ProjectReference).OfType<ProjectReferenceProjectItem>()) {
						if (reference.ReferencedProject is { } referenced && seen.Add(referenced))
							open.Enqueue(referenced);
					}
				}
				return null;
			}
		}

		public override Task<bool> BuildAsync(ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, IProgressMonitor progressMonitor)
		{
			return (ToolsetProject ?? this).BuildProjectAsync(this, options, feedbackSink, progressMonitor);
		}

		/// <summary>Builds <paramref name="project"/>, whose <see cref="ToolsetProject"/> this is, with the tools of this project.</summary>
		protected internal virtual Task<bool> BuildProjectAsync(MSBuildBasedProject project, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, IProgressMonitor progressMonitor)
		{
			return SD.MSBuildEngine.BuildAsync(project, options, feedbackSink, progressMonitor.CancellationToken);
		}
		
		public override ProjectBuildOptions CreateProjectBuildOptions(BuildOptions options, bool isRootBuildable)
		{
			ProjectBuildOptions projectOptions = base.CreateProjectBuildOptions(options, isRootBuildable);
			ISolution solution = this.ParentSolution;
			var solutionConfiguration = new ConfigurationAndPlatform(
				options.SolutionConfiguration ?? solution.ActiveConfiguration.Configuration,
				options.SolutionPlatform ?? solution.ActiveConfiguration.Platform);
			
			// Set property for solution configuration. This allows MSBuild to know the correct configuration for project references,
			// which is necessary to resolve the referenced project's OutputPath.
			projectOptions.Properties[SolutionConfigurationContents.PropertyName] = SolutionConfigurationContents.For(solution, solutionConfiguration);
			
			MSBuildInternals.AddMSBuildSolutionProperties(solution, projectOptions.Properties);
			
			return projectOptions;
		}
		#endregion
		
		#region Loading
		protected bool isLoading = true;
		
		public MSBuildBasedProject(ProjectLoadInformation loadInformation)
			: base(loadInformation)
		{
			this.itemsCollection = new ProjectItemCollection(this);
			this.configurationNames = new MSBuildConfigurationOrPlatformNameCollection(this, false);
			this.platformNames = new MSBuildConfigurationOrPlatformNameCollection(this, true);
			
			bool success = false;
			try {
				try {
					LoadProjectInternal(loadInformation);
				} catch (InvalidProjectFileException ex) {
					// MSB4132 (unknown ToolsVersion) does not normally occur: MSBuildInternals.ResolveSupportedToolsVersion
					// evaluates a ToolsVersion the installed MSBuild lacks with Current, so legacy 2.0/3.5/12.0 projects
					// load without the upgrade prompt older SharpDevelop showed here. Constructing a project never
					// prompts in any case (it may run on the solution builder's thread): it fails as an ErrorProject,
					// which the solution open reports.
					if (ex.ErrorCode == "MSB4132") {
						if (projectFile != null && projectFile.ToolsVersion == "12.0") {
							// ToolsVersion 12.0 not found: the user needs to install Microsoft Build Tools 2013
							throw new ToolNotFoundProjectLoadException(ex.Message, ex) {
								Description = "Microsoft Build Tools 2013 are necessary for opening Visual Studio 2013 solutions.",
								LinkTarget = "http://www.microsoft.com/en-us/download/details.aspx?id=40760"
							};
						} else {
							throw;
						}
					} else if (ex.ErrorCode == "MSB4019" && ex.BaseMessage.Contains("Microsoft.Portable.") && !ProfileList.IsPortableLibraryInstalled()) {
						throw new ToolNotFoundProjectLoadException(ex.Message, ex) {
							Description = CheckPortableLibraryInstalled.CouldNotFindToolsDescription,
							LinkTarget = CheckPortableLibraryInstalled.DownloadUrl
						};
					} else {
						throw;
					}
				}
				success = true;
			} catch (InvalidProjectFileException ex) {
				LoggingService.Warn(ex);
				LoggingService.Warn("ErrorCode = " + ex.ErrorCode);
				throw new ProjectLoadException(ex.Message, ex);
			} finally {
				if (!success)
					DisposeThisClass();
				isLoading = false;
			}
		}
		
		/// <summary>Opens a project file so that saving it keeps its blank lines and indentation.</summary>
		ProjectRootElement OpenRootElement(string fileName)
			=> ProjectRootElement.Open(fileName, MSBuildProjectCollection, preserveFormatting: true);

		void LoadProjectInternal(ProjectLoadInformation loadInformation)
		{
			projectFile = OpenRootElement(loadInformation.FileName);
			
			string userFileName = loadInformation.FileName + ".user";
			if (File.Exists(userFileName)) {
				try {
					userProjectFile = OpenRootElement(userFileName);
				} catch (InvalidProjectFileException ex) {
					throw new ProjectLoadException("Error loading user part " + userFileName + ":\n" + ex.Message, ex);
				}
			} else {
				userProjectFile = ProjectRootElement.Create(userFileName, MSBuildProjectCollection);
			}
			
			// Read IdGuid from project file.
			string idGuidString = GetEvaluatedProperty(ProjectGuidPropertyName);
			if (idGuidString != null) {
				Guid idGuid;
				if (Guid.TryParse(idGuidString, out idGuid)) {
					// Use 'base.' to avoid writing the changed ID back into the project file
					base.IdGuid = idGuid;
				}
			}
			CreateItemsListFromMSBuild();
			LoadConfigurationPlatformNamesFromMSBuild();
		}
		#endregion
		
		#region Saving
		/// <summary>Whether the project file or its .user file has changes that <see cref="AbstractProject.Save()"/> would write.</summary>
		public bool HasUnsavedChanges {
			get {
				lock (SyncRoot)
					// The .user file that does not exist yet is an empty one in memory, which counts as unsaved.
					return projectFile.HasUnsavedChanges || userProjectFile.HasUnsavedChanges && userProjectFile.Count > 0;
			}
		}

		/// <summary>
		/// Whether the file has this content already, but for line endings and white space at its end. Writing it would replace only
		/// those, which the user sees as a change of the whole file.
		/// </summary>
		static bool IsWritten(ProjectRootElement root, string fileName)
		{
			if (!FileUtility.IsEqualFileName(root.FullPath, fileName) || !File.Exists(fileName))
				return false;
			string text = null;
			SharingViolationRetry.Run(() => text = File.ReadAllText(fileName));
			return Comparable(text) == Comparable(root.RawXml);

			static string Comparable(string text) => text.ReplaceLineEndings("\n").TrimEnd();
		}

		/// <summary>
		/// MSBuild drops the line break at the end of the file and writes new elements with the system's line breaks, which the user
		/// would see as more changes: the file keeps the ones it had.
		/// </summary>
		internal static void SaveFile(ProjectRootElement root, string fileName)
		{
			string before = File.Exists(fileName) ? fileName : root.FullPath;
			string old = string.Empty;
			if (File.Exists(before))
				SharingViolationRetry.Run(() => old = File.ReadAllText(before, root.Encoding));
			SharingViolationRetry.Run(() => root.Save(fileName));
			if (!old.Contains('\n'))
				return;
			SharingViolationRetry.Run(() => {
				string saved = File.ReadAllText(fileName, root.Encoding);
				string text = old.EndsWith('\n') && !saved.EndsWith('\n') ? saved + "\n" : saved;
				bool windows = old.Contains("\r\n");
				// A file that mixes them has no line break of its own.
				if (!windows || !old.Replace("\r\n", "").Contains('\n'))
					text = text.ReplaceLineEndings(windows ? "\r\n" : "\n");
				if (text == saved)
					return;
				byte[] mark = root.Encoding.GetPreamble();
				bool marked = mark.Length > 0 && File.ReadAllBytes(fileName).AsSpan().StartsWith(mark);
				File.WriteAllBytes(fileName, (marked ? mark : Array.Empty<byte>()).Concat(root.Encoding.GetBytes(text)).ToArray());
			});
		}

		public override void Save(string fileName)
		{
			lock (SyncRoot) {
				SuspendChangeWatcher();
				try {
					watcher.Rename(fileName);
					// we need the global lock - if the file is being renamed,
					// MSBuild will update the global project collection
					lock (MSBuildInternals.SolutionProjectCollectionLock) {
						// A design-time build or the language host may still be reading the file (Windows
						// then refuses the write with a sharing violation); wait for it briefly.
						if (!IsWritten(projectFile, fileName))
							SaveFile(projectFile, fileName);
						//bool userProjectDirty = userProjectFile.HasUnsavedChanges;
						string userFile = fileName + ".user";
						if ((File.Exists(userFile) || userProjectFile.Count > 0) && !IsWritten(userProjectFile, userFile)) {
							SaveFile(userProjectFile, userFile);
						}
					}
				} finally {
					ResumeChangeWatcher();
				}
			}
			FileUtility.RaiseFileSaved(new FileNameEventArgs(fileName));
		}
		#endregion
		
		#region Active Configuration / Platform changed
		protected override void OnActiveConfigurationChanged(EventArgs e)
		{
			if (!isLoading) {
				lock (SyncRoot) {
					UnloadCurrentlyOpenProject();
					CreateItemsListFromMSBuild();
				}
			}
			base.OnActiveConfigurationChanged(e);
		}
		#endregion
		
		#region GetConfigurationNames / GetPlatformNames
		readonly MSBuildConfigurationOrPlatformNameCollection configurationNames, platformNames;
		
		public override IConfigurationOrPlatformNameCollection ConfigurationNames {
			get { return configurationNames; }
		}
		
		public override IConfigurationOrPlatformNameCollection PlatformNames {
			get { return platformNames; }
		}
		
		/// <summary>
		/// Load available configurations and platforms from the project file
		/// by looking at which conditions are used.
		/// </summary>
		protected internal void LoadConfigurationPlatformNamesFromMSBuild()
		{
			lock (SyncRoot) {
				ISet<string> configurationNames = new SortedSet<string>(ConfigurationAndPlatform.ConfigurationNameComparer);
				ISet<string> platformNames = new SortedSet<string>(ConfigurationAndPlatform.ConfigurationNameComparer);
				
				LoadConfigurationPlatformNamesFromMSBuildInternal(projectFile, configurationNames, platformNames);
				LoadConfigurationPlatformNamesFromMSBuildInternal(userProjectFile, configurationNames, platformNames);
				if (!string.IsNullOrEmpty(projectFile.Sdk)) {
					// The SDK's own lists: without them, a condition on Release would leave a project with no Debug. The project's
					// own value comes first; otherwise the evaluated one, which also holds a Directory.Build.props and the SDK defaults.
					configurationNames.UnionWith(DeclaredNames(projectFile, "Configurations") ?? EvaluatedNames("Configurations") ?? new[] { "Debug", "Release" });
					platformNames.UnionWith(DeclaredNames(projectFile, "Platforms") ?? EvaluatedNames("Platforms") ?? new[] { "AnyCPU" });
				}
				
				if (configurationNames.Count == 0) {
					configurationNames.Add("Debug");
					configurationNames.Add("Release");
				}
				if (platformNames.Count == 0) {
					platformNames.Add("AnyCPU");
				}
				
				var oldConfigurationNames = this.configurationNames.CreateSnapshot();
				var oldPlatformNames = this.platformNames.CreateSnapshot();
				this.configurationNames.SetContents(configurationNames);
				this.platformNames.SetContents(platformNames);
				this.configurationNames.OnCollectionChanged(oldConfigurationNames, configurationNames.ToArray());
				this.platformNames.OnCollectionChanged(oldPlatformNames, platformNames.ToArray());
			}
		}

		/// <summary>The names in an SDK-style project's <c>Configurations</c> or <c>Platforms</c>; null when it has none, or not as plain text.</summary>
		public static string[] DeclaredNames(ProjectRootElement project, string propertyName)
		{
			var property = project.PropertyGroups.Where(g => string.IsNullOrEmpty(g.Condition)).SelectMany(g => g.Properties)
				.LastOrDefault(p => string.IsNullOrEmpty(p.Condition) && MSBuildInternals.PropertyNameComparer.Equals(p.Name, propertyName));
			string inherited = propertyName == "Platforms" ? "AnyCPU" : "Debug;Release";
			var names = property?.Value.Replace("$(" + propertyName + ")", inherited, StringComparison.OrdinalIgnoreCase)
				.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			return names == null || names.Length == 0 || names.Any(n => n.Contains('$')) ? null : names;
		}

		/// <summary>The evaluated items of a type, as full paths, each with the evaluated value of one of its metadata.</summary>
		public KeyValuePair<string, string>[] GetEvaluatedItems(string itemType, string metadataName)
		{
			using (var c = OpenCurrentConfiguration()) {
				return c.Project.GetItems(itemType)
					.Select(item => new KeyValuePair<string, string>(Path.GetFullPath(Path.Combine(this.Directory.ToString(), item.EvaluatedInclude)), item.GetMetadataValue(metadataName)))
					.ToArray();
			}
		}

		/// <summary>The evaluated includes of items of these types in one configuration (null: the active one), by item type.</summary>
		public IReadOnlyDictionary<string, string[]> GetEvaluatedItemIncludes(string configuration, string platform, string targetFramework, IEnumerable<string> itemTypes)
		{
			using (var c = OpenConfiguration(configuration, platform, targetFramework)) {
				return itemTypes.Distinct(StringComparer.OrdinalIgnoreCase)
					.ToDictionary(type => type, type => c.Project.GetItems(type).Select(item => item.EvaluatedInclude).ToArray(), StringComparer.OrdinalIgnoreCase);
			}
		}

		string[] EvaluatedNames(string propertyName)
		{
			try {
				var names = (GetEvaluatedProperty(propertyName) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				return names.Length == 0 ? null : names;
			} catch (Exception ex) when (ex is Microsoft.Build.Exceptions.InvalidProjectFileException or InvalidOperationException) {
				LoggingService.Warn("Cannot evaluate " + propertyName + " of " + FileName, ex);
				return null;
			}
		}

		/// <summary>Writes the names of an SDK-style project's configurations or platforms, which is where the SDK looks for them.</summary>
		internal void DeclareNames(bool platforms, IEnumerable<string> names)
		{
			MSBuildSetProperty(projectFile, platforms ? "Platforms" : "Configurations", string.Join(";", names.Distinct(ConfigurationAndPlatform.ConfigurationNameComparer)), null,
				PropertyPosition.UseExistingOrCreateAfterLastPropertyGroup, false);
		}

		static void LoadConfigurationPlatformNamesFromMSBuildInternal(
			ProjectRootElement project,
			ICollection<string> configurationNames, ICollection<string> platformNames)
		{
			foreach (var g in project.PropertyGroups) {
				if (string.IsNullOrEmpty(g.Condition)) {
					var prop = g.Properties.FirstOrDefault(p => MSBuildInternals.PropertyNameComparer.Equals(p.Name, "Configuration"));
					if (prop != null && !string.IsNullOrEmpty(prop.Value)) {
						configurationNames.Add(prop.Value);
					}
					prop = g.Properties.FirstOrDefault(p => MSBuildInternals.PropertyNameComparer.Equals(p.Name, "Platform"));
					if (prop != null && !string.IsNullOrEmpty(prop.Value)) {
						platformNames.Add(prop.Value);
					}
				} else {
					var configFromCondition = ConfigurationAndPlatform.FromCondition(g.Condition);
					if (configFromCondition.Configuration != null) {
						configurationNames.Add(configFromCondition.Configuration);
					}
					if (configFromCondition.Platform != null) {
						platformNames.Add(configFromCondition.Platform);
					}
				}
			}
		}
		#endregion
		
		#region ProjectExtensions
		public override bool ContainsProjectExtension(string name)
		{
			ProjectExtensionsElement projectExtensions = GetExistingProjectExtensionsElement();
			if (projectExtensions != null) {
				return projectExtensions[name] != null;
			}
			return false;
		}

		public override void SaveProjectExtensions(string name, XElement element)
		{
			lock (SyncRoot) {
				ProjectExtensionsElement existing = GetExistingProjectExtensionsElement();
				if (existing == null) {
					existing = projectFile.CreateProjectExtensionsElement();
					projectFile.AppendChild(existing);
				}
				existing[name] = FormatProjectExtension(element);
			}
		}
		
		public override XElement LoadProjectExtensions(string name)
		{
			lock (SyncRoot) {
				ProjectExtensionsElement existing = GetExistingProjectExtensionsElement();
				if (existing == null) {
					existing = projectFile.CreateProjectExtensionsElement();
					return new XElement(name);
				}
				string content = existing[name];
				if (string.IsNullOrEmpty(content))
					return new XElement(name);
				try {
					return XElement.Parse(content);
				} catch (XmlException ex) {
					LoggingService.Warn(ex);
					return new XElement(name);
				}
			}
		}
		
		ProjectExtensionsElement GetExistingProjectExtensionsElement()
		{
			return projectFile.Children.OfType<ProjectExtensionsElement>().FirstOrDefault();
		}
		
		string FormatProjectExtension(XElement element)
		{
			var settings = new XmlWriterSettings {
				Indent = true,
				IndentChars = "  ",
				NewLineChars = "\r\n      ",
				NewLineHandling = NewLineHandling.Replace,
				OmitXmlDeclaration = true
			};
			var formattedText = new StringBuilder();
			using (XmlWriter writer = XmlWriter.Create(new StringWriter(formattedText), settings)) {
				element.WriteTo(writer);
			}
			return formattedText.ToString();
		}
		#endregion
		
		#region HasProjectType
		public override bool HasProjectType(Guid projectTypeGuid)
		{
			string guidList = GetEvaluatedProperty("ProjectTypeGuids");
			if (string.IsNullOrEmpty(guidList))
				return base.HasProjectType(projectTypeGuid);
			foreach (string guid in guidList.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
				Guid result;
				if (Guid.TryParse(guid, out result) && projectTypeGuid == result)
					return true;
			}
			return false;
		}
		
		public void AddProjectType(Guid projectTypeGuid)
		{
			string guidList = GetEvaluatedProperty("ProjectTypeGuids");
			if (string.IsNullOrEmpty(guidList))
				guidList = this.TypeGuid.ToString("B").ToUpperInvariant();
			SetProperty("ProjectTypeGuids", guidList + ";" + projectTypeGuid.ToString("B").ToUpperInvariant(), false);
			InvalidateBehavior();
		}
		
		public void RemoveProjectType(Guid projectTypeGuid)
		{
			string guidList = GetEvaluatedProperty("ProjectTypeGuids");
			if (!string.IsNullOrEmpty(guidList)) {
				List<string> remainingGuids = new List<string>();
				foreach (string guid in guidList.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
					Guid result;
					if (!(Guid.TryParse(guid, out result) && projectTypeGuid == result))
						remainingGuids.Add(guid);
				}
				SetProperty("ProjectTypeGuids", string.Join(";", remainingGuids), false);
				InvalidateBehavior();
			}
		}
		#endregion
	}
}
