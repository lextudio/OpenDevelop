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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project.Sdk;
using Microsoft.Build.Construction;
using Microsoft.Build.Execution;
using MSBuild = Microsoft.Build;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Messing with MSBuild's internals.
	/// </summary>
	public static class MSBuildInternals
	{
		/// <summary>
		/// SharpDevelop uses one project collection per solution.
		/// Code accessing one of those collections (even if indirectly through MSBuild) should lock on
		/// MSBuildInternals.SolutionProjectCollectionLock.
		/// The one exception is <see cref="ProjectPreEvaluation"/>, which evaluates a not-yet-published
		/// solution's projects concurrently and relies on MSBuild's own synchronization (see there).
		/// </summary>
		public readonly static object SolutionProjectCollectionLock = new object();
		
		// TODO: I think MSBuild actually uses OrdinalIgnoreCase. SharpDevelop 3.x just used string.operator ==, so I'm keeping
		// that setting until all code is ported to use PropertyNameComparer and we've verified what MSBuild is actually using.
		public readonly static StringComparer PropertyNameComparer = StringComparer.Ordinal;
		public readonly static StringComparer ConfigurationNameComparer = ConfigurationAndPlatform.ConfigurationNameComparer;
		static bool msbuildEnvironmentInitialized;
		
		/// <summary>
		/// Set once <see cref="InitializeMSBuildEnvironment"/> has run and found no .NET SDK whose
		/// host architecture matches this process's own (<see cref="RuntimeInformation.ProcessArchitecture"/>).
		/// Every SDK-style project load will fail in that state (there is no in-process-loadable
		/// Microsoft.Build.NuGetSdkResolver.dll at all) - callers that open solutions/projects
		/// should check this once and surface it to the user instead of letting it manifest only as
		/// a buried "SDK resolver assembly ... could not be loaded" build-channel message.
		/// </summary>
		public static bool NoCompatibleInProcessSdkFound { get; private set; }

		public static void InitializeMSBuildEnvironment()
		{
			if (msbuildEnvironmentInitialized)
				return;
			msbuildEnvironmentInitialized = true;

			// The OpenDevelop Extension project template builds against the IDE that opens or builds it: its project
			// reads this property to find Sdks/OpenDevelop.Addin.Sdk. Set before any project is evaluated, and inherited
			// by the dotnet processes that restore and build it. Always this IDE's folder, also in an IDE started from another.
			Environment.SetEnvironmentVariable("OpenDevelopRunningHostBin", AppContext.BaseDirectory);

			// Was: an independent GetDotnetInstallation()/manual "newest sdk/ subdirectory" scan
			// that didn't know about Homebrew's split package layout (the "dotnet" binary under
			// .../Cellar/dotnet/<version>/bin is a separate directory from the actual SDK/runtime
			// tree under .../Cellar/dotnet/<version>/libexec/sdk) - so on a machine where
			// DOTNET_HOST_PATH pointed at the Homebrew bin/ wrapper, "sdk" under that directory
			// never existed and this whole method silently no-opped, leaving MSBuildToolsPath/
			// MSBuildSDKsPath unset or stale. That broke in-process MSBuild project evaluation
			// (Microsoft.CSharp.targets not found), which starves SD.ProjectService.AllProjects
			// and - via RoslynWorkspaceHelper.GetSolution() - makes RoslynParser.Parse() return
			// null for every .cs file. DotNetSdkService.ResolvePathDotnetRoot() already handles the
			// Homebrew split correctly; route through the single shared SDK-resolution service
			// instead of this file's own, incomplete copy of the same logic (matching
			// MinimalMSBuildEngine, which already made this switch).
			//
			// Use the architecture-restricted resolver, not ResolveEffectiveSdk(): everything below
			// (MSBuildToolsPath, and especially the SdkResolvers copy further down) gets loaded
			// directly into THIS process, so an SDK whose own host is a different architecture is
			// worse than useless here - Microsoft.Build.NuGetSdkResolver.dll is a ReadyToRun image
			// built for that SDK's own architecture, and loading a mismatched one crashes every
			// SDK-style project load ("Format of the executable (.exe) or library (.dll) is
			// invalid") instead of merely failing to resolve. This was exactly how dist.ps1's
			// cross-published OpenDevelop-win-x64 ended up shipping an ARM64 resolver DLL when
			// built on this ARM64 dev machine - see the SharpDevelop.csproj comment on the (now
			// removed) DeployNuGetSdkResolver*/ targets this replaces.
			// This embedded MSBuild is part of the already-running IDE. It must remain on the SDK
			// selected at process startup; Tools > Options controls child project builds, not DLLs
			// loaded into this process after startup.
			var sdk = DotNetSdkService.ResolveStartupSdkForInProcessHosting();
			if (sdk?.RootPath == null || sdk.HighestSdkVersion == null) {
				NoCompatibleInProcessSdkFound = true;
				LoggingService.Error(
					$"No installed .NET SDK matches this process's architecture ({RuntimeInformation.ProcessArchitecture}). " +
					"SDK-style project loading (open/evaluate) will fail for every project until a matching-architecture " +
					".NET SDK 10 (or newer) is installed - see the setup instructions.");
				// Whatever manifest is on disk was written for a different SDK and must not outlive this
				// decision: leaving it turns "no usable SDK" into a project-load failure that blames a
				// missing DLL path in a folder the user never created.
				RemoveStaleNuGetSdkResolverManifest(Path.GetDirectoryName(typeof(MSBuildInternals).Assembly.Location));
				return;
			}

			foreach (var kv in DotNetSdkService.GetEnvironmentVariablesFor(sdk))
				Environment.SetEnvironmentVariable(kv.Key, kv.Value);

			string latestSdk = Path.Combine(sdk.RootPath, "sdk", sdk.HighestSdkVersion);
			latestSdkPath = latestSdk;

			Environment.SetEnvironmentVariable("MSBuildToolsPath", latestSdk);
			Environment.SetEnvironmentVariable("MSBuildToolsVersion", "Current");

			// Every SDK-style project unconditionally imports Microsoft.NET.Sdk.ImportWorkloads.props
			// (not just workload-based projects like MAUI - any plain Microsoft.NET.Sdk project pulls
			// it in), which resolves the "Microsoft.NET.SDK.WorkloadAutoImportPropsLocator" SDK via
			// the "Microsoft.NET.Sdk.WorkloadMSBuildSdkResolver" resolver. That resolver isn't
			// discoverable from this embedded engine's own SdkResolvers folder at all (no manifest
			// ships it, unlike the NuGet resolver's own), and even once manually deployed alongside
			// its full dependency closure, it still crashed trying to parse this process's
			// $(NetCoreTargetingPackRoot)-derived SDK version string as a workload release version -
			// so opening ANY project in this engine threw either "SDK ... could not be found" or a
			// deeper SDK Resolver Failure, leaving MSBuildBasedProject.GetEvaluatedProperty()
			// (OutputAssemblyFullPath, AssemblyName, etc.) unusable for every project, which starved
			// unit test discovery/build and made RoslynParser.Parse() return null for every .cs file.
			// This embedded engine has no use for workload-based SDKs (MAUI/Android/iOS workloads
			// aren't installed or relevant here) - MSBuildEnableWorkloadResolver=false is MSBuild's
			// own documented escape hatch to skip the whole workload-resolution props/resolver chain
			// instead of trying to make it succeed.
			Environment.SetEnvironmentVariable("MSBuildEnableWorkloadResolver", "false");

			LoggingService.InfoFormatted("MSBuild environment initialized: DOTNET_ROOT={0}, MSBuildSDKsPath={1}, MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET={2}",
				sdk.RootPath,
				Environment.GetEnvironmentVariable("MSBuildSDKsPath"),
				Environment.GetEnvironmentVariable("MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET"));

			// MSBuild's SdkResolverLoader looks for "SdkResolvers\<name>\<name>.dll" next to whichever
			// Microsoft.Build.dll is actually loaded in this process (this app's own bin/publish
			// directory for the embedded engine) - not relative to $(MSBuildToolsPath)/DOTNET_ROOT -
			// so the resolver DLL and its dependency closure still need to land there. Deploying
			// this at runtime, from the architecture-matched `sdk` resolved above, replaces the old
			// SharpDevelop.csproj build-time DeployNuGetSdkResolver*/ targets: those copied whatever
			// $(MSBuildToolsPath) happened to be on the machine that BUILT/PUBLISHED OpenDevelop,
			// which is only correct when that machine's own architecture happens to match the
			// published RuntimeIdentifier - copying here instead, from the SDK this process itself
			// resolved as architecture-compatible, is correct on every machine unconditionally and
			// needs no packaging-time knowledge of the eventual RuntimeIdentifier at all.
			//
			// The NuGet.*.dll set is deliberately NOT overwritten: those are also the assemblies
			// this app's own NuGet integration (NuGetPackageSearchService and friends) compiled
			// against, at the version Directory.Packages.props pins - while the SDK ships its own,
			// often newer, set. Overwriting them mixes two versions of one strongly-named closure
			// (an SDK NuGet.Common next to the app's NuGet.Commands) and the process then dies at
			// startup with "Could not load file or assembly 'NuGet.Common, Version=...'". Only fill
			// in what is genuinely missing, exactly as before.
			//
			// The resolver DLL itself is the one file that must track THIS process's architecture
			// rather than whatever a previous run or a packaging step left behind, so it is
			// replaced whenever the deployed copy is not loadable here - that is the actual bug
			// this whole code path exists to fix.
			string binDir = Path.GetDirectoryName(typeof(MSBuildInternals).Assembly.Location);
			if (IsInMacBundle(binDir)) {
				// A file that is new in the application makes its signature invalid. MSBuild reads this folder beside the application's own.
				string resolvers = null;
				try {
					resolvers = AddInMSBuildSdks.WriteResolverManifest(Path.Combine(binDir, "SdkResolvers", AddInMSBuildSdks.ResolverName, AddInMSBuildSdks.ResolverName + ".dll"),
						Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "OpenDevelop-SdkResolvers-IDE"));
				} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
					LoggingService.Warn("Could not write the SDK resolver manifests outside the application.", ex);
				}
				if (resolvers != null) {
					PointNuGetSdkResolverManifestAtSdk(latestSdk, resolvers);
					Environment.SetEnvironmentVariable("MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", resolvers);
				}
			} else if (!string.IsNullOrEmpty(binDir)) {
				// A packaged payload can be extracted somewhere the user cannot write (Program Files,
				// /usr/lib, a read-only image). None of these writes is required for the app to work:
				// a released payload already ships the NuGet.* closure, and the manifest is a cache
				// MSBuild works without. Each one therefore fails quietly instead of taking the
				// startup path down with it - and a locked or racing file has the same effect.
				foreach (string dependency in new[] {
					"NuGet.Common.dll",
					"NuGet.Configuration.dll",
					"NuGet.Frameworks.dll",
					"NuGet.Packaging.dll",
					"NuGet.ProjectModel.dll",
					"NuGet.Protocol.dll",
					"NuGet.Versioning.dll"
				}) {
					string source = Path.Combine(latestSdk, dependency);
					string destination = Path.Combine(binDir, dependency);
					try {
						if (!File.Exists(destination) && File.Exists(source))
							File.Copy(source, destination);
					} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
						LoggingService.Warn($"Could not deploy {dependency} beside the application: {ex.Message}");
					}
				}
				PointNuGetSdkResolverManifestAtSdk(latestSdk, Path.Combine(binDir, "SdkResolvers"));
			}
		}

		/// <summary>Whether this is a folder of an application for macOS, OpenDevelop.app/Contents/...</summary>
		public static bool IsInMacBundle(string folder) => folder != null && folder.Contains(".app/Contents/", StringComparison.Ordinal);

		/// <summary>
		/// Points this app's own NuGet SDK-resolver manifest at the resolver inside
		/// <paramref name="latestSdk"/>, instead of copying that resolver (and its NuGet.*
		/// dependency closure) in beside this assembly.
		///
		/// An SdkResolver manifest's &lt;Path&gt; may be absolute - MSBuild's SdkResolverLoader only
		/// rebases it against the manifest's own folder when it is relative - so the resolver can
		/// simply be loaded where it already lives. That matters for two reasons this code learned
		/// the hard way:
		/// - Microsoft.Build.NuGetSdkResolver.dll is a ReadyToRun image tied to its SDK's
		///   architecture. A copy taken at packaging time is only right when the building machine's
		///   architecture happened to match the published RuntimeIdentifier; cross-publishing
		///   win-x64 from an ARM64 machine baked in an ARM64 resolver, and every SDK-style project
		///   then failed to load ("Format of the executable (.exe) or library (.dll) is invalid").
		/// - The resolver's NuGet.* dependencies resolve from the resolver's own directory. Copying
		///   those in here instead would put the SDK's NuGet version next to the (different,
		///   Directory.Packages.props-pinned) one this app's own NuGet integration compiled
		///   against, and mixing one strongly-named closure like that kills the process at startup
		///   with "Could not load file or assembly 'NuGet.Common, Version=...'".
		///
		/// Loading it in place sidesteps both: the resolver is always the one belonging to the SDK
		/// this process already established is architecture-compatible, with its own matching
		/// dependencies beside it, and nothing about the app's own payload changes.
		/// </summary>
		static void PointNuGetSdkResolverManifestAtSdk(string latestSdk, string resolversFolder)
		{
			const string resolverName = "Microsoft.Build.NuGetSdkResolver";
			string resolverAssembly = Path.Combine(latestSdk, resolverName + ".dll");
			if (!File.Exists(resolverAssembly)) {
				LoggingService.Warn($"{resolverName}.dll not found in {latestSdk}; NuGet-based MSBuild Sdks will not resolve.");
				// An older manifest still names some other SDK's copy, which MSBuild reports as a
				// missing DLL rather than as the SDK problem it is.
				RemoveStaleManifest(resolversFolder);
				return;
			}

			string manifestPath = Path.Combine(resolversFolder, resolverName, resolverName + ".xml");
			string manifest = "<SdkResolver>" + Environment.NewLine
				+ "  <Path>" + System.Security.SecurityElement.Escape(resolverAssembly) + "</Path>" + Environment.NewLine
				+ "</SdkResolver>" + Environment.NewLine;

			try {
				// Rewrite only on change: the common case is an unchanged SDK selection, and this
				// runs on the startup path.
				if (File.Exists(manifestPath) && File.ReadAllText(manifestPath) == manifest)
					return;
				Directory.CreateDirectory(Path.GetDirectoryName(manifestPath));
				File.WriteAllText(manifestPath, manifest);
				LoggingService.Info($"Pointed {resolverName} manifest at {resolverAssembly} ({RuntimeInformation.ProcessArchitecture}).");
			} catch (IOException ex) {
				LoggingService.Warn($"Could not update the {resolverName} manifest at {manifestPath}.", ex);
			} catch (UnauthorizedAccessException ex) {
				LoggingService.Warn($"Could not update the {resolverName} manifest at {manifestPath}.", ex);
			}
		}

		/// <summary>
		/// Deletes this app's NuGet SDK-resolver manifest when the DLL it names no longer exists,
		/// and the resolver folder with it.
		///
		/// A manifest names an absolute path inside one SDK installation, so it only describes the
		/// machine that wrote it. A released payload that shipped one built on a different machine -
		/// or a payload whose SDK was later uninstalled - makes MSBuild fail every SDK-style project
		/// load with "Could not load SDK Resolver. A manifest file exists, but the path to the SDK
		/// Resolver DLL file could not be found", naming a path the user never created. With no
		/// manifest MSBuild simply has no extra resolver, NuGet-based Sdk resolution fails as an
		/// ordinary unresolved SDK, and the SDK-availability report says what is really missing.
		///
		/// The folder has to go as well: MSBuild's SdkResolverLoader rejects a resolver directory
		/// that holds neither a DLL nor a manifest ("SDK Resolver folder exists but without an SDK
		/// Resolver DLL or manifest file"), so deleting only the file turns the message above into
		/// that other message about the same folder the user never created.
		/// </summary>
		public static void RemoveStaleNuGetSdkResolverManifest(string binDir)
		{
			if (!string.IsNullOrEmpty(binDir))
				RemoveStaleManifest(Path.Combine(binDir, "SdkResolvers"));
		}

		static void RemoveStaleManifest(string resolversFolder)
		{
			const string resolverName = "Microsoft.Build.NuGetSdkResolver";
			string manifestPath = Path.Combine(resolversFolder, resolverName, resolverName + ".xml");
			if (!File.Exists(manifestPath))
				return;
			try {
				string declared = System.Xml.Linq.XDocument.Load(manifestPath)
					.Root?.Element("Path")?.Value?.Trim();
				if (!string.IsNullOrEmpty(declared) && System.IO.Path.IsPathRooted(declared) && File.Exists(declared))
					return;
				File.Delete(manifestPath);
				LoggingService.Info($"Removed the stale {resolverName} manifest at {manifestPath} (it named '{declared}', which does not exist).");
				RemoveResolverFolderIfEmpty(Path.GetDirectoryName(manifestPath));
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException) {
				LoggingService.Warn($"Could not remove the stale {resolverName} manifest at {manifestPath}.", ex);
			}
		}

		/// <summary>
		/// Deletes an SDK-resolver folder this app emptied, unless something else was deployed into
		/// it: a resolver that is still there (its DLL, another file) is a working resolver, and the
		/// folder is then not ours to remove.
		/// </summary>
		static void RemoveResolverFolderIfEmpty(string resolverDirectory)
		{
			if (string.IsNullOrEmpty(resolverDirectory) || !Directory.Exists(resolverDirectory))
				return;
			try {
				if (Directory.EnumerateFileSystemEntries(resolverDirectory).Any())
					return;
				Directory.Delete(resolverDirectory);
				LoggingService.Info($"Removed the empty SDK-resolver folder {resolverDirectory}.");
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				LoggingService.Warn($"Could not remove the empty SDK-resolver folder {resolverDirectory}.", ex);
			}
		}
		
		static string latestSdkPath;
		
		internal static string GetLatestSdkPath()
		{
			return latestSdkPath;
		}
		
		internal static void UnloadProject(MSBuild.Evaluation.ProjectCollection projectCollection, MSBuild.Evaluation.Project project)
		{
			lock (SolutionProjectCollectionLock) {
				projectCollection.UnloadProject(project);
			}
		}
		
		/// <summary>
		/// Reads the files a restore generates for a project again. MSBuild keeps every imported file it has read for as
		/// long as the collection lives and does not look at the disk again, not even for a project opened anew, so
		/// without this a changed package stayed invisible until the solution was reopened.
		/// </summary>
		internal static void ReloadRestoredImports(MSBuild.Evaluation.ProjectCollection projectCollection, string extensionsDirectory, string projectFileName)
		{
			foreach (string extension in new[] { ".nuget.g.props", ".nuget.g.targets" })
				ReloadImport(projectCollection, Path.Combine(extensionsDirectory, projectFileName + extension));
		}

		/// <summary>Reads an imported file again if it changed on disk, and forgets it if it is gone.</summary>
		internal static void ReloadChangedImport(MSBuild.Evaluation.ProjectCollection projectCollection, string file)
		{
			ReloadImport(projectCollection, file, onlyIfChanged: true);
			lock (SolutionProjectCollectionLock) {
				// For MSBuild a file exists as long as it has it in memory, also in Exists('...'), and it cannot be unloaded
				// while a project uses it. Under another name it is not found any more.
				if (!File.Exists(file) && ProjectRootElement.TryOpen(file, projectCollection) is { } gone)
					gone.FullPath = file + "." + Guid.NewGuid().ToString("N");
			}
		}

		/// <summary>Reads an imported file again. The projects that import it are evaluated anew on their next use.</summary>
		/// <param name="onlyIfChanged">Only when the file on disk is not the one that was read.</param>
		internal static void ReloadImport(MSBuild.Evaluation.ProjectCollection projectCollection, string file, bool onlyIfChanged = false)
		{
			try {
				var import = ProjectRootElement.TryOpen(file, projectCollection);
				if (import == null || !File.Exists(file))
					return;
				lock (SolutionProjectCollectionLock) { // projects of several threads can share the file
					if (!onlyIfChanged || import.LastWriteTimeWhenRead.ToUniversalTime() != File.GetLastWriteTimeUtc(file))
						import.Reload(false);
				}
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is MSBuild.Exceptions.InvalidProjectFileException) {
				// A restore may be writing it right now; the next refresh reads it.
				LoggingService.Warn("Could not read " + file + " again", ex);
			}
		}

		static MSBuild.Evaluation.Context.EvaluationContext sharedEvaluationContext;

		/// <summary>The context of the <see cref="BeginSharedEvaluation"/> scope in progress, or null.</summary>
		internal static MSBuild.Evaluation.Context.EvaluationContext SharedEvaluationContext {
			get {
				lock (SolutionProjectCollectionLock)
					return sharedEvaluationContext;
			}
		}

		/// <summary>
		/// Shares one MSBuild <see cref="MSBuild.Evaluation.Context.EvaluationContext"/> across every
		/// project evaluated until the returned scope is disposed. A shared context caches file-system
		/// lookups, wildcard (glob) expansion and SDK resolution between evaluations; opening a
		/// solution evaluates every project serially on the UI thread, and those were where the time
		/// went (doc/technotes/fast-mode.md step 3). It caches file-system state, so it must not
		/// outlive the batch: a context kept around would hide files added afterwards.
		/// </summary>
		public static IDisposable BeginSharedEvaluation()
		{
			lock (SolutionProjectCollectionLock) {
				if (sharedEvaluationContext != null)
					return new SharedEvaluationScope(owner: false); // nested: the outer scope owns it
				sharedEvaluationContext = MSBuild.Evaluation.Context.EvaluationContext.Create(
					MSBuild.Evaluation.Context.EvaluationContext.SharingPolicy.Shared);
				return new SharedEvaluationScope(owner: true);
			}
		}

		sealed class SharedEvaluationScope : IDisposable
		{
			bool owner;
			public SharedEvaluationScope(bool owner) { this.owner = owner; }
			public void Dispose()
			{
				if (!owner)
					return;
				owner = false;
				lock (SolutionProjectCollectionLock)
					sharedEvaluationContext = null;
			}
		}

		internal static MSBuild.Evaluation.Project LoadProject(MSBuild.Evaluation.ProjectCollection projectCollection, ProjectRootElement rootElement, IDictionary<string, string> globalProps)
		{
			InitializeMSBuildEnvironment();
			lock (SolutionProjectCollectionLock) {
				string toolsVersion = ResolveSupportedToolsVersion(projectCollection, rootElement);
				if (sharedEvaluationContext != null) {
					return MSBuild.Evaluation.Project.FromProjectRootElement(rootElement, new MSBuild.Definition.ProjectOptions {
						GlobalProperties = globalProps,
						ToolsVersion = toolsVersion,
						ProjectCollection = projectCollection,
						EvaluationContext = sharedEvaluationContext
					});
				}
				return new MSBuild.Evaluation.Project(rootElement, globalProps, toolsVersion, projectCollection);
			}
		}
		
		internal static ProjectInstance LoadProjectInstance(MSBuild.Evaluation.ProjectCollection projectCollection, ProjectRootElement rootElement, IDictionary<string, string> globalProps)
		{
			InitializeMSBuildEnvironment();
			lock (SolutionProjectCollectionLock) {
				string toolsVersion = ResolveSupportedToolsVersion(projectCollection, rootElement);
				return new ProjectInstance(rootElement, globalProps, toolsVersion, projectCollection);
			}
		}

		/// <summary>
		/// Evaluates legacy project XML with the installed MSBuild toolset. Modern dotnet MSBuild
		/// intentionally exposes only <c>Current</c>; passing an old XML attribute such as 4.0 or
		/// 12.0 explicitly therefore fails before project evaluation, even though the same project
		/// can normally be built by current MSBuild. Preserve the attribute on disk, but don't let
		/// it select a nonexistent toolset at runtime.
		/// </summary>
		internal static string ResolveSupportedToolsVersion(MSBuild.Evaluation.ProjectCollection projectCollection, ProjectRootElement rootElement)
		{
			string requested = rootElement.ToolsVersion;
			if (string.IsNullOrEmpty(requested))
				return projectCollection.DefaultToolsVersion;
			if (projectCollection.Toolsets.Any(toolset => string.Equals(toolset.ToolsVersion, requested, StringComparison.OrdinalIgnoreCase)))
				return requested;
			LoggingService.InfoFormatted("MSBuild ToolsVersion '{0}' from '{1}' is unavailable; evaluating with Current.",
				requested, rootElement.FullPath);
			return "Current";
		}
		
		public static void AddMSBuildSolutionProperties(ISolution solution, IDictionary<string, string> propertyDict)
		{
			propertyDict["SolutionDir"] = solution.Directory.ToStringWithTrailingBackslash();
			propertyDict["SolutionExt"] = solution.FileName.GetExtension();
			propertyDict["SolutionFileName"] = solution.FileName.GetFileName();
			propertyDict["SolutionName"] = solution.Name ?? string.Empty;
			propertyDict["SolutionPath"] = solution.FileName;
		}
		
		public const string MSBuildXmlNamespace = "http://schemas.microsoft.com/developer/msbuild/2003";
		
		#region Escaping
		/// <summary>
		/// Escapes special MSBuild characters ( '%', '*', '?', '@', '$', '(', ')', ';', "'" ).
		/// </summary>
		public static string Escape(string text)
		{
			return MSBuild.Evaluation.ProjectCollection.Escape(text);
		}
		
		/// <summary>
		/// Unescapes escaped MSBuild characters.
		/// </summary>
		public static string Unescape(string text)
		{
			return MSBuild.Evaluation.ProjectCollection.Unescape(text);
		}
		#endregion
		
		/// <summary>
		/// This is a special case in MSBuild we need to take care of.
		/// </summary>
		public static string FixPlatformNameForProject(string platformName)
		{
			if (ConfigurationAndPlatform.ConfigurationNameComparer.Equals(platformName, "Any CPU")) {
				return "AnyCPU";
			} else {
				return platformName;
			}
		}
		
		/// <summary>
		/// This is a special case in MSBuild we need to take care of.
		/// Opposite of FixPlatformNameForProject
		/// </summary>
		public static string FixPlatformNameForSolution(string platformName)
		{
			if (ConfigurationAndPlatform.ConfigurationNameComparer.Equals(platformName, "AnyCPU")) {
				return "Any CPU";
			} else {
				return platformName;
			}
		}
		
		internal static PropertyStorageLocations GetLocationFromCondition(MSBuild.Construction.ProjectElement element)
		{
			while (element != null) {
				if (!string.IsNullOrEmpty(element.Condition))
					return GetLocationFromCondition(element.Condition);
				element = element.Parent;
			}
			return PropertyStorageLocations.Base;
		}
		
		internal static PropertyStorageLocations GetLocationFromCondition(string condition)
		{
			if (string.IsNullOrEmpty(condition)) {
				return PropertyStorageLocations.Base;
			}
			PropertyStorageLocations location = 0; // 0 is unknown
			if (condition.IndexOf("$(Configuration)", StringComparison.OrdinalIgnoreCase) >= 0)
				location |= PropertyStorageLocations.ConfigurationSpecific;
			if (condition.IndexOf("$(Platform)", StringComparison.OrdinalIgnoreCase) >= 0)
				location |= PropertyStorageLocations.PlatformSpecific;
			return location;
		}
	}
}
