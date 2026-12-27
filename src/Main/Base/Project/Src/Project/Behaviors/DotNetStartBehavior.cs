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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project.Converter;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Project
{
	public class DotNetStartBehavior : ProjectBehavior
	{
		static string RemoveQuotes(string text)
		{
			if (text.StartsWith("\"") && text.EndsWith("\""))
				return text.Substring(1, text.Length - 2);
			else
				return text;
		}
		
		public DotNetStartBehavior(CompilableProject project, ProjectBehavior next = null)
			: base(project, next)
		{
			
		}
		
		new protected CompilableProject Project {
			get { return (CompilableProject)base.Project; }
		}
		
		public override bool IsStartable {
			get {
				switch (StartAction) {
					case StartAction.Project:
						return Project.OutputType == OutputType.Exe || Project.OutputType == OutputType.WinExe || RoslynComponentProfile != null;
					case StartAction.Program:
						return StartProgram.Length > 0;
					case StartAction.StartURL:
						return StartUrl.Length > 0;
					default:
						return base.IsStartable;
				}
			}
		}
		
		/// <summary>
		/// A library's <see cref="LaunchSettingsProfile.RoslynComponentCommandName"/> profile: starting the source generator or
		/// analyzer project then runs the compiler on the profile's target project, with the component loaded into it.
		/// Null for a program (it starts itself) and when the profile file is missing or not valid JSON.
		/// </summary>
		LaunchSettingsProfile RoslynComponentProfile {
			get {
				if (StartAction != StartAction.Project || Project.OutputType == OutputType.Exe || Project.OutputType == OutputType.WinExe)
					return null;
				try {
					return LaunchSettingsProfile.LoadRoslynComponent(Project.Directory, Project.Preferences);
				} catch (Exception ex) when (ex is ProjectStartException || ex is IOException || ex is UnauthorizedAccessException) {
					return null;
				}
			}
		}

		/// <summary>
		/// A Roslyn component asks MSBuild for its target project's compiler command line, which takes seconds: that runs off the
		/// UI thread, and the compiler starts once it is known. Every other project starts as before.
		/// </summary>
		public override void Start(bool withDebugging)
		{
			if (RoslynComponentProfile is { } profile)
				RoslynComponentLaunch.Start(Project, profile, withDebugging);
			else
				base.Start(withDebugging);
		}

		public override ProcessStartInfo CreateStartInfo()
		{
			switch (StartAction) {
				case StartAction.Project:
					if (RoslynComponentProfile is { } component)
						return RoslynComponentLaunch.CreateStartInfoAsync(Project, component).GetAwaiter().GetResult();
					var psi = CreateStartInfo(Project.OutputAssemblyFullPath, Project.Directory, StartWorkingDirectory, StartArguments);
					UseRuntimeOfProjectSdk(Project, psi);
					// dotnet run applies the project's launch profile; so does starting it here (the one the launch-target drop-down shows as selected).
					LaunchTargetService.GetProjectLaunchProfile(Project)?.ApplyTo(psi, Project.Directory,
						argumentsConfigured: StartArguments.Length > 0,
						workingDirectoryConfigured: StartWorkingDirectory.Length > 0);
					return WithNativeDebugging(psi);
				case StartAction.Program:
					return WithNativeDebugging(CreateStartInfo(StartProgram, Project.Directory, StartWorkingDirectory, StartArguments));
				case StartAction.StartURL:
					string url = StartUrl;
					if (!FileUtility.IsUrl(url))
						url = "http://" + url;
					return new ProcessStartInfo(url);
				default:
					return base.CreateStartInfo();
			}
		}
		
		
		/// <summary>
		/// Creates a <see cref="ProcessStartInfo"/> for the specified program, using
		/// arguments and working directory from the project options.
		/// </summary>
		public static ProcessStartInfo CreateStartInfo(string program, string projectDirectory, string startWorkingDirectory, string startArguments)
		{
			program = RemoveQuotes(program);
			if (!FileUtility.IsValidPath(program)) {
				throw new ProjectStartException(program + " is not a valid path; the process cannot be started.");
			}
			ProcessStartInfo psi = new ProcessStartInfo();
			psi.FileName = Path.Combine(projectDirectory, program);
			string workingDir = StringParser.Parse(startWorkingDirectory);
			
			if (workingDir.Length == 0) {
				psi.WorkingDirectory = Path.GetDirectoryName(psi.FileName);
			} else {
				workingDir = RemoveQuotes(workingDir);
				
				if (!FileUtility.IsValidPath(workingDir)) {
					throw new ProjectStartException("Working directory '" + workingDir + "' is invalid; the process cannot be started. You can specify the working directory in the project options.");
				}
				psi.WorkingDirectory = Path.Combine(projectDirectory, workingDir);
			}
			psi.Arguments = StringParser.Parse(startArguments);
			
			if (!File.Exists(psi.FileName)) {
				throw new ProjectStartException(psi.FileName + " does not exist and cannot be started.");
			}
			if (!System.IO.Directory.Exists(psi.WorkingDirectory)) {
				throw new ProjectStartException("Working directory " + psi.WorkingDirectory + " does not exist; the process cannot be started. You can specify the working directory in the project options.");
			}
			RemoveHostBuildEnvironment(psi);
			return psi;
		}

		/// <summary>Set in the start info of a program whose native code is debugged too: tells the debugger.</summary>
		public const string NativeDebuggingVariable = "OD_NATIVE_DEBUGGING";

		static bool HasNativeDebuggingProperty(IProject project) => project is MSBuildBasedProject msbuildProject
			&& string.Equals(msbuildProject.GetEvaluatedProperty("EnableUnmanagedDebugging"), "true", StringComparison.OrdinalIgnoreCase);

		/// <summary>Whether the debugger can debug native code on this machine: on Windows x64 only.</summary>
		public static bool CanDebugNativeCode => OperatingSystem.IsWindows()
			&& System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64;

		/// <summary>
		/// Whether the debugger is for the native code of <paramref name="project"/> too, by its option or its launch profile, on a system
		/// where it can: the runtime takes no code changes then.
		/// </summary>
		internal static bool DebugsNativeCode(IProject project) =>
			CanDebugNativeCode && (HasNativeDebuggingProperty(project) || LaunchTargetService.GetProjectLaunchProfile(project)?.NativeDebugging == true);

		ProcessStartInfo WithNativeDebugging(ProcessStartInfo psi)
		{
			// The property that Visual Studio keeps the same option in
			if (HasNativeDebuggingProperty(Project))
				psi.Environment[NativeDebuggingVariable] = "1";
			return psi;
		}

		/// <summary>
		/// The project's output assembly as an extension asks for it (<c>StartProjectSessionAsync</c>): in the project's
		/// folder like <c>dotnet run</c>, with the asked launch profile, and with the request's arguments and variables over
		/// the profile's. The project's own start options (start program, arguments) are for the user's start and not used.
		/// </summary>
		internal static ProcessStartInfo CreateSessionStartInfo(CompilableProject project, OpenDevelop.Extensibility.Workspaces.ProjectSessionRequest request)
		{
			string directory = project.Directory.ToString();
			var psi = CreateStartInfo(project.OutputAssemblyFullPath, directory, "", "");
			psi.WorkingDirectory = directory;
			UseRuntimeOfProjectSdk(project, psi);
			LaunchSettingsProfile profile = !request.UseLaunchProfile ? null
				: request.LaunchProfile == null ? LaunchTargetService.GetProjectLaunchProfile(project)
				: LaunchSettingsProfile.LoadAll(directory).FirstOrDefault(p => p.Name == request.LaunchProfile);
			ApplySession(psi, directory, profile, request);
			return psi;
		}

		public static void ApplySession(ProcessStartInfo psi, string directory, LaunchSettingsProfile profile, OpenDevelop.Extensibility.Workspaces.ProjectSessionRequest request)
		{
			profile?.ApplyTo(psi, directory, argumentsConfigured: request.Arguments != null, workingDirectoryConfigured: false);
			foreach (string argument in request.Arguments ?? Array.Empty<string>())
				psi.ArgumentList.Add(argument);
			if (request.Environment != null) {
				foreach (var variable in request.Environment)
					psi.Environment[variable.Key] = variable.Value;
			}
		}

		/// <summary>
		/// The start info that runs a project's output without the debugger. A project's start info names its output assembly,
		/// which for an SDK-style project is the managed .dll. Run the apphost beside it when there is one (what
		/// <c>dotnet run</c> runs), or else the .dll under a dotnet host: the project SDK's root when <see cref="DotNetStartBehavior"/>
		/// chose one (DOTNET_ROOT in the start info), otherwise the host the IDE runs on.
		/// A program file is started with UseShellExecute false so the launch profile's environment reaches it; anything else
		/// (a StartAction.StartURL project's URL) goes to the shell, which is what opens it in the browser.
		/// </summary>
		public static ProcessStartInfo CreateRunStartInfo(ProcessStartInfo processStartInfo)
		{
			string target = processStartInfo.FileName;
			if (string.IsNullOrEmpty(target) || !File.Exists(target)) {
				processStartInfo.UseShellExecute = true;
				return processStartInfo;
			}
			processStartInfo.UseShellExecute = false;
			if (!string.Equals(Path.GetExtension(target), ".dll", StringComparison.OrdinalIgnoreCase))
				return processStartInfo;
			string apphost = Path.ChangeExtension(target, OperatingSystem.IsWindows() ? ".exe" : null);
			if (File.Exists(apphost)) {
				processStartInfo.FileName = apphost;
				return processStartInfo;
			}
			string dotnet = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
			string host;
			if (processStartInfo.Environment.TryGetValue("DOTNET_ROOT", out var root) && !string.IsNullOrEmpty(root))
				host = Path.Combine(root, dotnet);
			else
				host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath ? hostPath : dotnet;
			processStartInfo.FileName = host;
			if (processStartInfo.ArgumentList.Count > 0) {
				processStartInfo.ArgumentList.Insert(0, target);
				return processStartInfo;
			}
			string arguments = processStartInfo.Arguments;
			processStartInfo.Arguments = "\"" + target + "\"" + (string.IsNullOrEmpty(arguments) ? string.Empty : " " + arguments);
			return processStartInfo;
		}

		/// <summary>
		/// The program runs on the .NET of the SDK that built it, which may exist only in that SDK's root and not in the
		/// machine-wide install that the apphost uses by itself: a net11.0 project built with a pre-release SDK 11, or any
		/// project when Options names an SDK in a folder of its own. Point the apphost at that root then.
		/// </summary>
		static void UseRuntimeOfProjectSdk(CompilableProject project, ProcessStartInfo psi)
		{
			var choice = ICSharpCode.SharpDevelop.Project.Sdk.DotNetSdkService.ResolveSdkForProject(project);
			if (choice?.Sdk?.RootPath == null || choice.IsDefault && !RunsOnlyWithRoot(choice.Sdk, psi.FileName))
				return;
			foreach (string name in new[] { "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X86" })
				psi.Environment.Remove(name);
			psi.Environment["DOTNET_ROOT"] = choice.Sdk.RootPath;
		}

		/// <summary>
		/// Whether a program needs to be told of the root of the SDK that the IDE uses for every project, and can run there:
		/// the apphost does not look there by itself, the root has the frameworks that the program names in its
		/// runtimeconfig.json, and the apphost has the root's processor architecture (another one dies on that root's hostfxr).
		/// </summary>
		internal static bool RunsOnlyWithRoot(ICSharpCode.SharpDevelop.Project.Sdk.DotNetSdkInfo sdk, string program)
		{
			if (string.IsNullOrEmpty(program) || IsMachineWide(sdk.RootPath))
				return false;
			string apphost = CompilableProject.GetFileBesideOutput(program, OperatingSystem.IsWindows() ? ".exe" : "");
			if (File.Exists(apphost) && sdk.Architecture is { } architecture
				&& ICSharpCode.SharpDevelop.Project.Sdk.DotNetSdkService.DetectHostArchitecture(apphost) is { } own && own != architecture)
				return false;
			return HasFrameworksOf(sdk.RootPath, CompilableProject.GetFileBesideOutput(program, ".runtimeconfig.json"));
		}

		/// <summary>
		/// Whether an apphost looks in this .NET root without being told: the installers' folders, and those of an architecture below them.
		/// Not a folder that is only on PATH or in the user's home, though the IDE lists such a one as a system SDK too.
		/// </summary>
		internal static bool IsMachineWide(string root)
		{
			string[] installs = OperatingSystem.IsWindows() ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") }
				: OperatingSystem.IsMacOS() ? new[] { "/usr/local/share/dotnet" }
				: new[] { "/usr/share/dotnet", "/usr/lib/dotnet", "/usr/lib64/dotnet" };
			var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
			return installs.Any(install => string.Equals(folder, install, comparison) || string.Equals(Path.GetDirectoryName(folder), install, comparison));
		}

		/// <summary>Whether a .NET root has each framework of a program in the asked major version, not older than asked.</summary>
		static bool HasFrameworksOf(string root, string runtimeConfig)
		{
			try {
				using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(runtimeConfig));
				if (!document.RootElement.TryGetProperty("runtimeOptions", out var options))
					return false;
				var frameworks = new List<System.Text.Json.JsonElement>();
				if (options.TryGetProperty("framework", out var one))
					frameworks.Add(one);
				if (options.TryGetProperty("frameworks", out var several))
					frameworks.AddRange(several.EnumerateArray());
				return frameworks.Count > 0 && frameworks.All(framework => {
					string folder = Path.Combine(root, "shared", framework.GetProperty("name").GetString());
					Version asked = NumbersOf(framework.GetProperty("version").GetString());
					return asked != null && Directory.Exists(folder) && Directory.EnumerateDirectories(folder)
						.Select(path => NumbersOf(Path.GetFileName(path))).Any(found => found != null && found.Major == asked.Major && found >= asked);
				});
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) {
				return false; // not built, or self-contained: the program finds its .NET by itself
			}
		}

		static Version NumbersOf(string version) => Version.TryParse(version?.Split('-')[0], out var numbers) ? numbers : null;

		/// <summary>
		/// The IDE exports DOTNET_ROOT and a set of MSBuild* variables for its own IN-PROCESS
		/// MSBuild hosting (build/common.psm1's Set-DotNetEnv, and dotnet-env.sh). A launched
		/// application inherits that environment, and on a machine with both an ARM64 and an x64
		/// .NET installed it is actively wrong: OpenDevelop runs ARM64, so DOTNET_ROOT points at
		/// the ARM64 install, and an x64 apphost pointed there dies before Main with
		/// "Failed to load hostfxr.dll, HRESULT: 0x800700C1 - Ensure the library matches the
		/// current process architecture". That message goes to the IDE's stdout, so from the UI
		/// the launch simply does nothing - Hot Reload reports a successful build and no window
		/// ever appears.
		///
		/// Clearing these lets the apphost resolve the runtime its normal way, which selects the
		/// install matching its own bitness. PATH is deliberately left alone: the app may depend
		/// on it, and its ordering only matters to a child that shells out to `dotnet` itself.
		/// </summary>
		public static void RemoveHostBuildEnvironment(ProcessStartInfo psi)
		{
			psi.Environment.Remove("DOTNET_ROOT");
			psi.Environment.Remove("DOTNET_ROOT(x86)");
			psi.Environment.Remove("DOTNET_HOST_PATH");
			psi.Environment.Remove("MSBuildSDKsPath");
			psi.Environment.Remove("MSBuildExtensionsPath");
			psi.Environment.Remove("MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET");
			psi.Environment.Remove("MSBUILD_NUGET_PATH");
			psi.Environment.Remove("MSBuildEnableWorkloadResolver");
		}
		
		public override void ProjectCreationComplete()
		{
			TargetFramework fx = Project.CurrentTargetFramework;
			if (fx != null && fx.Version >= Versions.V3_5) {
				AddDotnet35References();
			}
			if (fx != null && fx.Version >= Versions.V4_0) {
				AddDotnet40References();
			}
			if (fx != null)
				UpdateAppConfig(fx);
			if (Project.OutputType != OutputType.Library) {
				if (fx != null && fx.Supports32BitPreferredOption) {
					Project.SetProperty(null, Project.ActiveConfiguration.Platform, "Prefer32Bit", "True", PropertyStorageLocations.PlatformSpecific, true);
				} else {
					Project.SetProperty(null, Project.ActiveConfiguration.Platform, "PlatformTarget", "x86", PropertyStorageLocations.PlatformSpecific, true);
				}
			}
			base.ProjectCreationComplete();
		}
		
		public override ItemType GetDefaultItemType(string fileName)
		{
			string extension = Path.GetExtension(fileName);
			if (".resx".Equals(extension, StringComparison.OrdinalIgnoreCase)
			    || ".resources".Equals(extension, StringComparison.OrdinalIgnoreCase))
				return ItemType.EmbeddedResource;
			
			return base.GetDefaultItemType(fileName);
		}
		
		public override CompilerVersion CurrentCompilerVersion {
			get {
				switch (Project.MinimumSolutionVersion) {
					case SolutionFormatVersion.VS2005:
						return CompilerVersion.MSBuild20;
					case SolutionFormatVersion.VS2008:
						return CompilerVersion.MSBuild35;
					case SolutionFormatVersion.VS2010:
					case SolutionFormatVersion.VS2012:
						return CompilerVersion.MSBuild40;
					default:
						throw new NotSupportedException();
				}
			}
		}
		
		public override IEnumerable<CompilerVersion> GetAvailableCompilerVersions()
		{
			List<CompilerVersion> versions = new List<CompilerVersion>();
			if (DotnetDetection.IsDotnet35SP1Installed()) {
				versions.Add(CompilerVersion.MSBuild20);
				versions.Add(CompilerVersion.MSBuild35);
			}
			versions.Add(CompilerVersion.MSBuild40);
			return versions;
		}
		
		public override TargetFramework CurrentTargetFramework {
			get {
				string fxVersion = Project.TargetFrameworkVersion ?? string.Empty;
				string fxProfile = Project.TargetFrameworkProfile ?? string.Empty;
				foreach (var fx in SD.ProjectService.TargetFrameworks) {
					if (fx.TargetFrameworkVersion == fxVersion && fx.TargetFrameworkProfile == fxProfile)
						return fx;
				}
				return null;
			}
		}
		
		public override IEnumerable<TargetFramework> GetAvailableTargetFrameworks()
		{
			return SD.ProjectService.TargetFrameworks.Where(fx => fx.IsAvailable());
		}
		
		public override void UpgradeProject(CompilerVersion newVersion, TargetFramework newFramework)
		{
			if (!Project.IsReadOnly) {
				lock (Project.SyncRoot) {
					TargetFramework oldFramework = Project.CurrentTargetFramework;
					if (newVersion != null && GetAvailableCompilerVersions().Contains(newVersion)) {
						Project.ToolsVersion = newVersion.MSBuildVersion.Major + "." + newVersion.MSBuildVersion.Minor;
					}
					if (newFramework != null) {
						UpdateAppConfig(newFramework);
						
						((MSBuildBasedProject)Project).SetProperty(null, null, "TargetFrameworkVersion", newFramework.TargetFrameworkVersion, PropertyStorageLocations.Base, true);
						((MSBuildBasedProject)Project).SetProperty(null, null, "TargetFrameworkProfile", newFramework.TargetFrameworkProfile, PropertyStorageLocations.Base, true);
						
						if (oldFramework != null && oldFramework.Version < Versions.V3_5 && newFramework.Version >= Versions.V3_5)
							AddDotnet35References();
						else if (oldFramework != null && oldFramework.Version >= Versions.V3_5 && newFramework.Version < Versions.V3_5)
							RemoveDotnet35References();
						
						if (oldFramework != null && oldFramework.Version < Versions.V4_0 && newFramework.Version >= Versions.V4_0)
							AddDotnet40References();
						else if (oldFramework != null && oldFramework.Version >= Versions.V4_0 && newFramework.Version < Versions.V4_0)
							RemoveDotnet40References();
					}
					AddOrRemoveExtensions();
					Project.Save();
					ResXConverter.UpdateResourceFiles(Project);
				}
			}
		}
		
		void AddDotnet35References()
		{
			AddReferenceIfNotExists("System.Core", "3.5");
			
			if (Project.GetItemsOfType(ItemType.Reference).Any(r => string.Equals(r.Include, "System.Data", StringComparison.OrdinalIgnoreCase))) {
				AddReferenceIfNotExists("System.Data.DataSetExtensions", "3.5");
			}
			if (Project.GetItemsOfType(ItemType.Reference).Any(r => string.Equals(r.Include, "System.Xml", StringComparison.OrdinalIgnoreCase))) {
				AddReferenceIfNotExists("System.Xml.Linq", "3.5");
			}
		}
		
		void RemoveDotnet35References()
		{
			// undo "AddDotnet35References"
			RemoveReference("System.Core");
			RemoveReference("System.Data.DataSetExtensions");
			RemoveReference("System.Xml.Linq");
		}
		
		void AddDotnet40References()
		{
			AddReferenceIfNotExists("Microsoft.CSharp", "4.0");
			if (Project.GetItemsOfType(ItemType.Reference).Any(r => string.Equals(r.Include, "WindowsBase", StringComparison.OrdinalIgnoreCase))) {
				AddReferenceIfNotExists("System.Xaml", "4.0");
			}
		}
		
		void RemoveDotnet40References()
		{
			RemoveReference("Microsoft.CSharp");
			RemoveReference("System.Xaml");
		}
		
		void AddReferenceIfNotExists(string name, string requiredTargetFramework)
		{
			if (!(Project.GetItemsOfType(ItemType.Reference).Any(r => string.Equals(r.Include, name, StringComparison.OrdinalIgnoreCase)))) {
				ReferenceProjectItem rpi = new ReferenceProjectItem(Project, name);
				if (requiredTargetFramework != null)
					rpi.SetMetadata("RequiredTargetFramework", requiredTargetFramework);
				Project.Items.Add(rpi);
			}
		}
		
		void RemoveReference(string name)
		{
			ProjectItem reference = Project.GetItemsOfType(ItemType.Reference).FirstOrDefault(r => string.Equals(r.Include, name, StringComparison.OrdinalIgnoreCase));
			if (reference != null)
				Project.Items.Remove(reference);
		}
		
		void UpdateAppConfig(TargetFramework newFramework)
		{
			// When changing the target framework, update any existing app.config
			// Also, for applications (not libraries), create an app.config is it is required for the target framework
			bool createAppConfig = newFramework.RequiresAppConfigEntry && (Project.OutputType != OutputType.Library && Project.OutputType != OutputType.Module);
			
			string appConfigFileName = CompilableProject.GetAppConfigFile(Project, createAppConfig);
			if (appConfigFileName == null)
				return;
			
			using (FakeXmlViewContent xml = new FakeXmlViewContent(appConfigFileName)) {
				if (xml.Document != null) {
					XElement configuration = xml.Document.Root;
					XElement startup = configuration.Element("startup");
					if (startup == null) {
						startup = new XElement("startup");
						if (configuration.HasElements && configuration.Elements().First().Name == "configSections") {
							// <configSections> must be first element
							configuration.Elements().First().AddAfterSelf(startup);
						} else {
							startup = configuration.AddFirstWithIndentation(startup);
						}
					}
					XElement supportedRuntime = startup.Element("supportedRuntime");
					if (supportedRuntime == null) {
						supportedRuntime = startup.AddFirstWithIndentation(new XElement("supportedRuntime"));
					}
					supportedRuntime.SetAttributeValue("version", newFramework.SupportedRuntimeVersion);
					supportedRuntime.SetAttributeValue("sku", newFramework.SupportedSku);
				}
			}
		}
		
		protected virtual void AddOrRemoveExtensions()
		{
		}
		
		#region CreateProjectItem
		/// <summary>
		/// Creates a new projectItem for the passed itemType
		/// </summary>
		public override ProjectItem CreateProjectItem(IProjectItemBackendStore item)
		{
			switch (item.ItemType.ItemName) {
				case "Reference":
					return new ReferenceProjectItem(Project, item);
				case "ProjectReference":
					return new ProjectReferenceProjectItem(Project, item);
				case "COMReference":
					return new ComReferenceProjectItem(Project, item);
				case "Import":
					return new ImportProjectItem(Project, item);
					
				case "None":
				case "Compile":
				case "EmbeddedResource":
				case "Resource":
				case "Content":
				case "Folder":
					return new FileProjectItem(Project, item);
					
				case "WebReferenceUrl":
					return new WebReferenceUrl(Project, item);
					
				case "WebReferences":
					return new WebReferencesProjectItem(Project, item);
					
				case "WCFMetadata":
					return new ServiceReferencesProjectItem(Project, item);
					
				case "WCFMetadataStorage":
					return new ServiceReferenceProjectItem(Project, item);
					
				default:
					if (Project.AvailableFileItemTypes.Contains(item.ItemType)
					    || SafeFileExists(Project.Directory, item.EvaluatedInclude))
						return new FileProjectItem(Project, item);
					
					return base.CreateProjectItem(item);
			}
		}
		
		static bool SafeFileExists(string directory, string fileName)
		{
			try {
				return File.Exists(Path.Combine(directory, fileName));
			} catch (Exception) {
				return false;
			}
		}
		#endregion
		
		#region Starting (debugging)
		public string StartProgram {
			get {
				return ((MSBuildBasedProject)Project).GetEvaluatedProperty("StartProgram") ?? "";
			}
			set {
				((MSBuildBasedProject)Project).SetProperty("StartProgram", string.IsNullOrEmpty(value) ? null : value);
			}
		}
		
		public string StartUrl {
			get {
				return ((MSBuildBasedProject)Project).GetEvaluatedProperty("StartURL") ?? "";
			}
			set {
				((MSBuildBasedProject)Project).SetProperty("StartURL", string.IsNullOrEmpty(value) ? null : value);
			}
		}
		
		public StartAction StartAction {
			get {
				string propertyValue = ((MSBuildBasedProject)Project).GetEvaluatedProperty("StartAction") ?? "Project";
				StartAction action;
				if (Enum.TryParse(propertyValue, out action))
					return action;
				else
					return StartAction.Project;
			}
			set {
				((MSBuildBasedProject)Project).SetProperty("StartAction", value.ToString());
			}
		}
		
		public string StartArguments {
			get {
				return ((MSBuildBasedProject)Project).GetEvaluatedProperty("StartArguments") ?? "";
			}
			set {
				((MSBuildBasedProject)Project).SetProperty("StartArguments", string.IsNullOrEmpty(value) ? null : value);
			}
		}
		
		public string StartWorkingDirectory {
			get {
				return ((MSBuildBasedProject)Project).GetEvaluatedProperty("StartWorkingDirectory") ?? "";
			}
			set {
				((MSBuildBasedProject)Project).SetProperty("StartWorkingDirectory", string.IsNullOrEmpty(value) ? null : value);
			}
		}
		#endregion
	}
}
