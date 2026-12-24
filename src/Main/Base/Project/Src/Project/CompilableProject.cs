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
using System.Runtime.InteropServices.ComTypes;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project.Converter;

namespace ICSharpCode.SharpDevelop.Project
{
	public enum OutputType {
		[Description("${res:Dialog.Options.PrjOptions.Configuration.CompileTarget.Exe}")]
		Exe,
		[Description("${res:Dialog.Options.PrjOptions.Configuration.CompileTarget.WinExe}")]
		WinExe,
		[Description("${res:Dialog.Options.PrjOptions.Configuration.CompileTarget.Library}")]
		Library,
		[Description("${res:Dialog.Options.PrjOptions.Configuration.CompileTarget.Module}")]
		Module
	}
	
	/// <summary>
	/// A compilable project based on MSBuild.
	/// </summary>
	public abstract class CompilableProject : MSBuildBasedProject, IUpgradableProject
	{
		#region Static methods
		/// <summary>
		/// Gets the file extension of the assembly created when building a project
		/// with the specified output type.
		/// Example: OutputType.Exe => ".exe"
		/// </summary>
		public static string GetExtension(OutputType outputType)
		{
			switch (outputType) {
				case OutputType.WinExe:
				case OutputType.Exe:
					// The modern SDK's generated apphost has no extension on macOS/Linux (just
					// AssemblyName) -- ".exe" is a Windows-only apphost naming convention. Using
					// it unconditionally here made DotNetStartBehavior.CreateStartInfo() build a
					// path that never exists on macOS/Linux, so "Start"/"Debug" always failed with
					// ProjectStartException before ever launching the debugger.
					return System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
						? ".exe" : "";
				case OutputType.Module:
					return ".netmodule";
				default:
					return ".dll";
			}
		}
		#endregion
		
		/// <summary>
		/// A list of project properties that cause reparsing of references when they are changed.
		/// </summary>
		protected readonly ISet<string> reparseReferencesSensitiveProperties = new SortedSet<string>();
		
		/// <summary>
		/// A list of project properties that cause reparsing of code when they are changed.
		/// </summary>
		protected readonly ISet<string> reparseCodeSensitiveProperties = new SortedSet<string>();
		
		protected CompilableProject(ProjectCreateInformation information)
			: base(information)
		{
			bool sdkStyle = !string.IsNullOrEmpty(information.Sdk);

			this.OutputType = OutputType.Exe;
			SetProperty("RootNamespace", information.RootNamespace);
			SetProperty("AssemblyName", information.ProjectName);

			if (information.TargetFramework != null) {
				SetProperty(null, null, "TargetFrameworkVersion", information.TargetFramework.TargetFrameworkVersion, PropertyStorageLocations.Base, true);
				if (!string.IsNullOrEmpty(information.TargetFramework.TargetFrameworkProfile)) {
					SetProperty(null, null, "TargetFrameworkProfile", information.TargetFramework.TargetFrameworkProfile, PropertyStorageLocations.Base, true);
				}
			}

			if (sdkStyle) {
				// None of OutputPath/DebugSymbols/DebugType/Optimize below - the SDK's own
				// Debug/Release-conditioned defaults already cover all four, and writing them
				// explicitly here is exactly the noise that made a real SDK-style project look
				// legacy: no project in this repo that actually uses Sdk="..." has any of these
				// four properties in its file.
				LoadConfigurationPlatformNamesFromMSBuild();
				return;
			}

			SetProperty("Debug", null, "OutputPath", @"bin\Debug\",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			SetProperty("Release", null, "OutputPath", @"bin\Release\",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			LoadConfigurationPlatformNamesFromMSBuild();

			SetProperty("Debug", null, "DebugSymbols", "True",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			SetProperty("Release", null, "DebugSymbols", "False",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			
			SetProperty("Debug", null, "DebugType", "Full",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			SetProperty("Release", null, "DebugType", "None",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			
			SetProperty("Debug", null, "Optimize", "False",
			            PropertyStorageLocations.ConfigurationSpecific, true);
			SetProperty("Release", null, "Optimize", "True",
			            PropertyStorageLocations.ConfigurationSpecific, true);
		}
		
		protected CompilableProject(ProjectLoadInformation information)
			: base(information)
		{
		}
		
		/// <summary>
		/// Gets the path where temporary files are written to during compilation.
		/// </summary>
		[Browsable(false)]
		public DirectoryName IntermediateOutputFullPath {
			get {
				string outputPath = GetEvaluatedProperty("IntermediateOutputPath");
				if (string.IsNullOrEmpty(outputPath)) {
					outputPath = GetEvaluatedProperty("BaseIntermediateOutputPath");
					if (string.IsNullOrEmpty(outputPath)) {
						outputPath = "obj";
					}
					outputPath = Path.Combine(outputPath, this.ActiveConfiguration.Configuration);
				}
				return Directory.CombineDirectory(outputPath);
			}
		}
		
		/// <summary>
		/// Gets the full path to the xml documentation file generated by the project, or
		/// <c>null</c> if no xml documentation is being generated.
		/// </summary>
		[Browsable(false)]
		public string DocumentationFileFullPath {
			get {
				string file = GetEvaluatedProperty("DocumentationFile");
				if (string.IsNullOrEmpty(file))
					return null;
				return Path.Combine(Directory, file);
			}
		}
		
		// Make Language abstract again to ensure backend-binding implementers don't forget
		// to set it.
		public abstract override string Language {
			get;
		}
		
		[Browsable(false)]
		public string TargetFrameworkVersion {
			get { return GetEvaluatedProperty("TargetFrameworkVersion") ?? "v2.0"; }
			set { SetProperty("TargetFrameworkVersion", value); }
		}
		
		[Browsable(false)]
		public string TargetFrameworkProfile {
			get { return GetEvaluatedProperty("TargetFrameworkProfile"); }
			set { SetProperty("TargetFrameworkProfile", value); }
		}
		
		public override string AssemblyName {
			get { return GetEvaluatedProperty("AssemblyName") ?? Name; }
			set { SetProperty("AssemblyName", value); }
		}
		
		public override string RootNamespace {
			get { return GetEvaluatedProperty("RootNamespace") ?? ""; }
			set { SetProperty("RootNamespace", value); }
		}
		
		/// <summary>
		/// The full path of the assembly generated by the project.
		/// </summary>
		public override FileName OutputAssemblyFullPath {
			get {
				string outputPath = GetActiveTargetFrameworkProperty("OutputPath") ?? "";
				string extension = HasNoLauncher(GetActiveTargetFrameworkProperty("UseAppHost"), GetActiveTargetFrameworkProperty("TargetFrameworkIdentifier"))
					? ".dll" : GetExtension(OutputType);
				return Directory.CombineDirectory(outputPath).CombineFile(AssemblyName + extension);
			}
		}

		/// <summary>
		/// A file the build writes beside an assembly or program, such as its .pdb or .runtimeconfig.json. A program has no extension on macOS
		/// and Linux, so <c>Path.ChangeExtension</c> would take ".App" of "My.App" for one.
		/// </summary>
		/// <param name="output">The path of the .dll, .exe or program without an extension, such as <see cref="OutputAssemblyFullPath"/>.</param>
		/// <param name="extension">With its dot; empty for the program itself on macOS and Linux.</param>
		public static string GetFileBesideOutput(string output, string extension)
		{
			if (string.IsNullOrEmpty(output))
				return output;
			return Path.GetExtension(output).ToLowerInvariant() is ".dll" or ".exe" ? Path.ChangeExtension(output, null) + extension : output + extension;
		}

		/// <summary>
		/// Whether a program of the project is its .dll only, started with <c>dotnet</c>: the SDK writes no launcher with
		/// <c>UseAppHost=false</c>. A .NET Framework program is always an .exe.
		/// </summary>
		public static bool HasNoLauncher(string useAppHost, string targetFrameworkIdentifier)
			=> string.Equals(useAppHost, "false", StringComparison.OrdinalIgnoreCase)
				&& string.Equals(targetFrameworkIdentifier, ".NETCoreApp", StringComparison.OrdinalIgnoreCase);

		string GetActiveTargetFrameworkProperty(string propertyName)
		{
			var targetFramework = ProjectTargetFrameworkService.GetActiveTargetFramework(this);
			return string.IsNullOrEmpty(targetFramework)
				? GetEvaluatedProperty(propertyName)
				: GetEvaluatedProperty(propertyName, targetFramework);
		}
		
		/// <summary>
		/// The full path of the folder where the project's primary output files go.
		/// </summary>
		public DirectoryName OutputFullPath {
			get {
				string outputPath = GetEvaluatedProperty("OutputPath");
				// CombineDirectory() cleans up any back references.
				// e.g. C:\windows\system32\..\system becomes C:\windows\system
				return Directory.CombineDirectory(outputPath);
			}
		}
		
		[Browsable(false)]
		public OutputType OutputType {
			get {
				// SDK-style projects conventionally omit <OutputType> entirely for libraries
				// (e.g. test projects) -- GetEvaluatedProperty then returns "" (undefined MSBuild
				// property, not null), so the old "?? Exe" fallback never even triggered; the
				// empty string failed Enum.Parse and fell to the catch block's "Exe" default
				// instead. That made OutputAssemblyFullPath compute a nonexistent
                // "<AssemblyName>" (macOS/Linux apphost-shaped) or "<AssemblyName>.exe" path for
				// what's actually a plain "<AssemblyName>.dll" library, breaking anything that
				// needs the real build output (e.g. MtpTestProject silently found no test
				// assembly to discover tests from). Default to Library, matching the SDK's own
				// implicit convention.
				var value = GetEvaluatedProperty("OutputType");
				if (string.IsNullOrEmpty(value))
					return OutputType.Library;
				try {
					return (OutputType)Enum.Parse(typeof(OutputType), value, true);
				} catch (ArgumentException) {
					return OutputType.Library;
				}
			}
			set {
				SetProperty("OutputType", value.ToString());
			}
		}
		
		protected override void OnActiveConfigurationChanged(EventArgs e)
		{
			base.OnActiveConfigurationChanged(e);
			if (!isLoading) {
				Reparse(true, true);
			}
		}
		
		protected override void OnPropertyChanged(ProjectPropertyChangedEventArgs e)
		{
			base.OnPropertyChanged(e);
			if (e.PropertyName == "TargetFrameworkVersion")
				CreateItemsListFromMSBuild();
			if (!isLoading) {
				bool reparseReferences = reparseReferencesSensitiveProperties.Contains(e.PropertyName);
				bool reparseCode = reparseCodeSensitiveProperties.Contains(e.PropertyName);
				Reparse(reparseReferences, reparseCode);
				if (MSBuildInternals.PropertyNameComparer.Equals(e.PropertyName, "OutputType"))
					outputTypeChanged = true;
			}
		}

		bool outputTypeChanged;

		public override void Save(string fileName)
		{
			base.Save(fileName);
			// Only now: a multi-targeted project's language-service slices are evaluated from the file.
			if (outputTypeChanged) {
				outputTypeChanged = false;
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new ProjectOutputTypeChangedMessageEventArgs(this));
			}
		}
		
		void Reparse(bool references, bool code)
		{
			lock (SyncRoot) {
				if (projectContentContainer == null)
					return; // parsing hasn't started yet; no need to re-parse
				projectContentContainer.SetAssemblyName(this.AssemblyName);
				projectContentContainer.SetLocation(this.OutputAssemblyFullPath);
				if (references) {
					projectContentContainer.ReparseReferences();
				}
				if (code) {
					projectContentContainer.SetCompilerSettings(CreateCompilerSettings());
					projectContentContainer.ReparseCode();
				}
			}
		}
		
		public StartAction StartAction {
			get {
				try {
					return (StartAction)Enum.Parse(typeof(StartAction), GetEvaluatedProperty("StartAction") ?? "Project");
				} catch (ArgumentException) {
					return StartAction.Project;
				}
			}
			set {
				SetProperty("StartAction", value.ToString());
			}
		}
		
		protected override ProjectBehavior CreateDefaultBehavior()
		{
			return new DotNetStartBehavior(this, base.CreateDefaultBehavior());
		}
		
		
		public override void Dispose()
		{
			lock (SyncRoot) {
				if (projectContentContainer != null)
					projectContentContainer.Dispose();
			}
			base.Dispose();
		}
		
		public override SolutionFormatVersion MinimumSolutionVersion {
			get {
				SolutionFormatVersion v = base.MinimumSolutionVersion;
				var fx = this.CurrentTargetFramework;
				// Check if the current target framework has higher requirements than the ToolsVersion:
				if (fx != null && fx.MinimumSolutionVersion > v) {
					v = fx.MinimumSolutionVersion;
				}
				return v;
			}
		}
		
		#region IUpgradableProject
		[Browsable(false)]
		public virtual bool UpgradeDesired {
			get {
				return MinimumSolutionVersion < SolutionFormatVersion.VS2010;
			}
		}
		
		public virtual CompilerVersion CurrentCompilerVersion {
			get { return GetOrCreateBehavior().CurrentCompilerVersion; }
		}
		
		public virtual TargetFramework CurrentTargetFramework {
			get { return GetOrCreateBehavior().CurrentTargetFramework; }
		}
		
		public virtual IEnumerable<CompilerVersion> GetAvailableCompilerVersions()
		{
			return GetOrCreateBehavior().GetAvailableCompilerVersions();
		}
		
		public virtual IEnumerable<TargetFramework> GetAvailableTargetFrameworks()
		{
			return GetOrCreateBehavior().GetAvailableTargetFrameworks();
		}
		
		public virtual void UpgradeProject(CompilerVersion newVersion, TargetFramework newFramework)
		{
			if (!IsReadOnly)
				GetOrCreateBehavior().UpgradeProject(newVersion, newFramework);
		}
		
		public static FileName GetAppConfigFile(IProject project, bool createIfNotExists)
		{
			FileName appConfigFileName = Core.FileName.Create(Path.Combine(project.Directory, "app.config"));
			
			if (!File.Exists(appConfigFileName)) {
				if (createIfNotExists) {
					File.WriteAllText(appConfigFileName,
					                  "<?xml version=\"1.0\"?>" + Environment.NewLine +
					                  "<configuration>" + Environment.NewLine
					                  + "</configuration>");
				} else {
					return null;
				}
			}
			
			if (!project.IsFileInProject(appConfigFileName)) {
				FileProjectItem fpi = new FileProjectItem(project, ItemType.None, "app.config");
				project.Items.Add(fpi);
				SD.FileService.FireFileCreated(appConfigFileName, false);
				ICSharpCode.ILSpy.Util.MessageBus.Send(project, new ProjectTreeChangedMessageEventArgs(project));
			}
			return appConfigFileName;
		}
		#endregion
		
		#region Type System
		volatile ProjectContentContainer projectContentContainer;
		IUpdateableAssemblyModel assemblyModel;
		
		protected void InitializeProjectContent(IProjectContent initialProjectContent)
		{
			lock (SyncRoot) {
				if (projectContentContainer != null)
					throw new InvalidOperationException("Already initialized.");
				projectContentContainer = new ProjectContentContainer(this, initialProjectContent);
				projectContentContainer.SetCompilerSettings(CreateCompilerSettings());
			}
		}
		
		protected virtual object CreateCompilerSettings()
		{
			return null;
		}
		
		public override IProjectContent ProjectContent {
			get {
				var c = projectContentContainer;
				return c != null ? c.ProjectContent : null;
			}
		}
		
		public override IAssemblyModel AssemblyModel {
			get {
				ThreadAffinity.VerifyAccess();
				if (assemblyModel == null) {
					assemblyModel = new StubUpdateableAssemblyModel();
				}
				return assemblyModel;
			}
		}
		
		public override void OnParseInformationUpdated(ParseInformationEventArgs args)
		{
			var c = projectContentContainer;
			if (c != null)
				c.ParseInformationUpdated(args.OldUnresolvedFile, args.NewUnresolvedFile);
			// OnParseInformationUpdated is called inside a lock, but we don't want to raise the event inside that lock.
			// To ensure events are raised in the same order, we always invoke on the main thread.
			SD.MainThread.InvokeAsyncAndForget(delegate { ParseInformationUpdated(null, args); });
		}
		
		public override event EventHandler<ParseInformationEventArgs> ParseInformationUpdated = delegate {};
		#endregion
	}

	sealed class StubUpdateableAssemblyModel : IUpdateableAssemblyModel
	{
		public string AssemblyName { get; set; }
		public string FullAssemblyName { get; set; }

		public ITypeDefinitionModelCollection TopLevelTypeDefinitions => EmptyTypeDefinitionModelCollection.Instance;
		public IModelCollection<INamespaceModel> Namespaces => ImmutableModelCollection<INamespaceModel>.Empty;
		public INamespaceModel RootNamespace => EmptyNamespaceModel.Instance;
		public IEntityModelContext Context => null;
		public FileName Location => null;
		public IAssemblyReferencesModel References => EmptyAssemblyReferencesModel.Instance;

		public void Update(IUnresolvedFile oldFile, IUnresolvedFile newFile) {}
		public void Update(IList<IUnresolvedTypeDefinition> oldFile, IList<IUnresolvedTypeDefinition> newFile) {}
		public void UpdateReferences(IReadOnlyList<DomAssemblyName> references) {}
	}
}
