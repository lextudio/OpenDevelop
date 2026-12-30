// Real (not mocked) IMSBuildEngine. The original MSBuildEngine (Project/Build/MSBuildEngine/*.cs,
// excluded from this MVP build - see SharpDevelop.csproj's <Compile Remove>) drives builds through
// a separate out-of-process worker (BuildWorkerManager/WorkerProcess/
// ICSharpCode.SharpDevelop.BuildWorker), which is itself a WinForms console project out of MVP
// scope. This class also runs the build out-of-process, but via a plain `dotnet build` child
// process instead of that bespoke IPC worker.
//
// That's not a shortcut - it's necessary. An earlier version of this class used
// Microsoft.Build.Execution.BuildManager in-process, which failed with MSB4062
// ("Could not load type 'Microsoft.Build.Framework.IMultiThreadableTask'") the moment an SDK task
// actually ran. Root cause: this app's hosting SDK (librewpf's local net10.0 preview install)
// bundles a Microsoft.NET.Build.Tasks.dll built against a newer Microsoft.Build.Framework API than
// whatever copy of that assembly is already loaded in this process (evaluation-only MSBuild work,
// like Solution Explorer's project-item listing, never hits this because it never executes a
// task). Neither clearing MSBuildSDKsPath-style environment variables nor passing an explicit
// MSBuildSDKsPath global property changed the outcome - .NET's SDK/task resolution for a hosted
// BuildManager is tied to the current process's own runtime location, not something a
// ProjectCollection call site can override. A separate `dotnet build` process gets its own clean
// MSBuild host and entirely sidesteps the shared-assembly-identity conflict - which is exactly why
// the original SharpDevelop authors used a separate worker process for this in the first place.
//
// Not implemented: CompileTaskNames/AdditionalTargetFiles/AdditionalMSBuildLoggers/
// MSBuildLoggerFilters are the extension points the (excluded) real engine used for its logger
// pipeline; nothing in this MVP build populates or reads them, so they're empty/no-op here.
// ResolveAssemblyReferences returns only additionalReferences (real resolution would need the same
// out-of-process approach as BuildAsync; not needed yet - RoslynWorkspaceHelper.GetMetadataReferences
// already falls back to the host runtime's trusted platform assemblies when this comes back empty).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Project
{
	sealed class MinimalMSBuildEngine : IMSBuildEngine, IBatchAssemblyReferenceResolver, ITargetFrameworkReferenceResolver, ICompilerOptionsFileWriter
	{
		public ISet<string> CompileTaskNames { get; } = new HashSet<string> { "Csc", "Vbc", "CoreCompile" };

		public IEnumerable<KeyValuePair<string, string>> GlobalBuildProperties {
			get { yield break; }
		}

		public IList<FileName> AdditionalTargetFiles { get; } = new List<FileName>();
		public IList<IMSBuildAdditionalLogger> AdditionalMSBuildLoggers { get; } = new List<IMSBuildAdditionalLogger>();
		public IList<IMSBuildLoggerFilter> MSBuildLoggerFilters { get; } = new List<IMSBuildLoggerFilter>();

		// Which dotnet host/SDK to run builds with is no longer hardcoded here - it's resolved
		// fresh on every build from DotNetSdkService (Options > .NET SDK), the single place this
		// choice is made across build/debug/test. Not necessarily the same SDK hosting this
		// process itself (see the type-level comment) - just needs its own consistent SDK/MSBuild
		// toolset, which any selected installed SDK provides.

		static readonly object pinLock = new object();

		/// <summary>
		/// A temp folder whose global.json pins <paramref name="sdkVersion"/> exactly (pre-releases
		/// allowed). Projects built side by side share it, and so may another IDE instance: the file is
		/// written to a unique temp name and moved into place, so a reader never sees it half-written,
		/// and an unchanged file is left alone. A failure is an InvalidOperationException, which every
		/// caller reports as a build or resolution error instead of letting it escape.
		/// </summary>
		static string PinnedSdkDirectory(string sdkVersion)
		{
			string directory = Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "OpenDevelop-sdk-pin", sdkVersion);
			string globalJson = Path.Combine(directory, "global.json");
			string content = "{\n  \"sdk\": {\n    \"version\": \"" + sdkVersion + "\",\n    \"rollForward\": \"disable\",\n    \"allowPrerelease\": true\n  }\n}\n";
			try {
				lock (pinLock) {
					Directory.CreateDirectory(directory);
					if (File.Exists(globalJson) && File.ReadAllText(globalJson) == content)
						return directory;
					string temp = globalJson + "." + Guid.NewGuid().ToString("N") + ".tmp";
					File.WriteAllText(temp, content);
					File.Move(temp, globalJson, overwrite: true);
				}
				return directory;
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				// Another IDE instance may have just written the same content; that is fine.
				try {
					if (File.Exists(globalJson) && File.ReadAllText(globalJson) == content)
						return directory;
				} catch (Exception inner) when (inner is IOException || inner is UnauthorizedAccessException) {
				}
				throw new InvalidOperationException(
					"Could not prepare the global.json that pins .NET SDK " + sdkVersion + " in " + directory + ": " + ex.Message, ex);
			}
		}

		/// <summary>The SDK that <see cref="CreateDotnetCommand"/> uses when given no choice.</summary>
		static DotNetSdkService.SdkChoice DefaultChoice()
		{
			return DotNetSdkService.ResolveSdkForProject(null);
		}

		/// <summary><see cref="DefaultChoice()"/> from an SDK list the caller already has, so a build that
		/// also prints that list scans the machine (one process per root) only once.</summary>
		static DotNetSdkService.SdkChoice DefaultChoice(IReadOnlyList<DotNetSdkInfo> discovered)
		{
			var effective = DotNetSdkService.ResolveEffectiveSdk(discovered, DotNetSdkService.SelectedSdkRootPath);
			return effective == null ? null : new DotNetSdkService.SdkChoice { Sdk = effective, Version = effective.HighestSdkVersion, IsDefault = true };
		}

		/// <summary>
		/// A run of `dotnet` that is being put together, or of the MSBuild of Visual Studio when the user chose that (<see cref="VisualStudioBuildTools"/>). Its output is read through <see cref="ProgramOutputReading"/>, as UTF-8, which
		/// is what dotnet and MSBuild write: decoded with the console's OEM code page (CP936/GBK on a Chinese Windows), localized
		/// output turned into mojibake (issue #17).
		/// </summary>
		sealed class DotnetCommand
		{
			readonly DotNetSdkService.SdkChoice choice;

			public DotnetCommand(DotNetSdkService.SdkChoice choice)
			{
				this.choice = choice;
				foreach (System.Collections.DictionaryEntry variable in System.Environment.GetEnvironmentVariables())
					Environment[(string)variable.Key] = (string)variable.Value;
			}

			public string WorkingDirectory { get; set; }
			public List<string> Arguments { get; } = new List<string>();

			/// <summary>The complete environment: at first that of the IDE.</summary>
			public Dictionary<string, string> Environment { get; } =
				new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

			public IProgramProcess Start()
			{
				var (executable, arguments) = VisualStudioBuildTools.GetProgram(choice, Arguments, Environment);
				return ChildProcessStarter.Current.Start(new ProgramProcessStart {
					Executable = executable,
					Arguments = arguments,
					WorkingDirectory = WorkingDirectory,
					Environment = Environment,
					Output = ProgramOutput.Separate
				});
			}
		}

		/// <summary>
		/// The child-process setup shared by <see cref="BuildAsync"/> and
		/// <see cref="ResolveAssemblyReferences"/>: selected SDK, scrubbed environment, pinned
		/// locale, and a working directory outside this repo. Both paths need exactly the same
		/// treatment - see the comments inside - and having two copies of it is how they drift.
		/// </summary>
		/// <param name="choice">The SDK for the project being built (<see cref="DotNetSdkService.ResolveSdkForProject"/>);
		/// null means the IDE's effective SDK, as before.</param>
		static DotnetCommand CreateDotnetCommand(DotNetSdkService.SdkChoice choice = null)
		{
			// Backstop for every child `dotnet` run (restore, build, reference resolution): a Restricted
			// workspace must not execute its own targets. Callers that can degrade check first.
			WorkspaceTrust.ThrowIfDenied(TrustCapability.ExecuteBuild);
			// No fallback: with no supported (.NET 10+) SDK there is no host to launch, and running
			// the build under an older one is exactly what made a net10.0 project fail with an
			// unexplained missing-import error (issue #19) instead of a message naming the cause.
			choice ??= DefaultChoice();
			if (choice == null)
				throw new InvalidOperationException(
					"No .NET 10 (or newer) SDK is installed, so this build cannot run. Install one"
					+ " side-by-side (\"winget install Microsoft.DotNet.SDK.10\"), or select one under"
					+ " Tools > Options > .NET SDK, then build again.");
			var sdk = choice.Sdk;
			LoggingService.Info("Build child process: " + sdk.DotnetExecutablePath + " (SDK " + choice.Version + ")");
			var command = new DotnetCommand(choice) {
				// Deliberately NOT project.Directory: dotnet's SDK resolution walks up from the
				// current working directory looking for global.json, and OpenDevelop's own repo
				// root pins an SDK version (librewpf's local preview install) that this build
				// process is specifically trying to avoid (see the type-level comment). Running
				// from outside the repo tree - with an absolute project path as the build target -
				// sidesteps that pin entirely.
				WorkingDirectory = Path.GetTempPath()
			};
			// This app's own process is launched with DOTNET_ROOT/DOTNET_HOST_PATH/MSBuildSDKsPath-
			// family variables pointing at whatever SDK launch.sh pinned it to; a child process
			// inherits them by default, which would make the dotnet muxer resolve right back to
			// that SDK regardless of which dotnet binary is actually invoked here. Clear them, then
			// set them explicitly to match the selected SDK - deterministic either way, instead of
			// clearing-and-hoping the child's own global.json/PATH resolution lands on the right one.
			foreach (string name in new[] {
				"DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_HOST_PATH", "DOTNET_MULTILEVEL_LOOKUP",
				"MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBuildExtensionsPath32", "MSBuildExtensionsPath64",
				"MSBuildToolsPath", "MSBuildToolsVersion", "MSBuildEnableWorkloadResolver",
				"MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBUILD_EXE_PATH"
			}) {
				command.Environment.Remove(name);
			}
			if (choice.IsPreview || choice.PinnedByGlobalJson) {
				// The muxer picks an SDK by itself from the working directory's global.json (or the
				// newest in its root). Pin the exact pre-release chosen for this project, from a folder
				// of its own, so a root with several SDKs cannot hand the build a different one.
				command.WorkingDirectory = PinnedSdkDirectory(choice.Version);
			}
			foreach (var kv in DotNetSdkService.GetEnvironmentVariablesFor(sdk, choice.Version)) {
				// Only propagate variables the dotnet muxer itself requires. The remaining
				// entries are in-process MSBuild settings. In particular, this application's
				// bundled SdkResolvers folder contains the ARM64 NuGet resolver; exposing it
				// to an x64 child makes WinUI builds fail with MSB4244.
				if (string.Equals(kv.Key, "DOTNET_ROOT", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(kv.Key, "DOTNET_HOST_PATH", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(kv.Key, "MSBuildSDKsPath", StringComparison.OrdinalIgnoreCase))
					command.Environment[kv.Key] = kv.Value;
			}
			// This app's own process may be running under a non-invariant/non-English OS locale
			// (LANG/LC_ALL inherited from the desktop session), and some MSBuild tasks parse
			// culture-sensitive content internally; pinning the build child to en_US.UTF-8 makes
			// that parsing deterministic regardless of the app's own locale.
			//
			// Do NOT also set DOTNET_SYSTEM_GLOBALIZATION_INVARIANT here. It contradicts the two
			// lines below - in globalization-invariant mode the only valid culture is the invariant
			// one, so "en-US" becomes an invalid culture identifier - and any compiler that
			// constructs a CultureInfo for its own diagnostics then fails outright. The F# compiler
			// does exactly that and aborts every build with:
			//   error FS0193 : internal error : Only the invariant culture is supported in
			//   globalization-invariant mode ... 'en-US' is an invalid culture identifier
			// Determinism is already achieved by the explicit locale, without disabling ICU.
			command.Environment["LANG"] = "en_US.UTF-8";
			command.Environment["LC_ALL"] = "en_US.UTF-8";
			// MSBuild SDKs that add-ins ship (Sdk="OpenDevelop.Python.Sdk"): OpenDevelop's resolver alone, which is AnyCPU, finds
			// them through OPENDEVELOP_ADDIN_SDKS, inherited from this process.
			if (ICSharpCode.SharpDevelop.Project.AddInMSBuildSdks.ChildResolversFolder is { } addInResolvers)
				command.Environment["MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET"] = addInResolvers;
			// The Android SDK the IDE debugs with; on its own the Android workload takes the folder its own configuration file names,
			// which may hold no platform (XA5207).
			AndroidSdkLocator.AddTo(command.Environment);
			// No MSBuild server for anything the IDE starts (issue #38). The server (/nodemode:8) is built to
			// outlive its client and keeps the evaluation caches of everything it built; started from the IDE
			// it outlived the IDE too (4 GB after dotnet/aspire). Builds keep reusable worker nodes, which make
			// the next build faster and exit on their own once idle; reference resolution also drops those
			// (MakeEphemeral). An inherited "1" from the IDE's own environment must not turn it back on.
			command.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
			// Keep LANG/LC_ALL at en_US for the deterministic internal parsing above, but let
			// MSBuild's own messages follow the IDE language, so the Output pad is not a mix of
			// localized IDE lines and English MSBuild/SDK lines. The per-diagnostic lines keep
			// their English "error"/"warning" severity tokens, so BuildOutputDiagnostics still matches.
			string uiLanguage = ResourceService.Language;
			if (!string.IsNullOrEmpty(uiLanguage)) {
				// MSBuild forwards the UI language to the C# compiler as PreferredUILang, and csc
				// rejects a full culture such as "zh-Hant-TW" with warning CS2038 ("invalid language
				// name"). Pass the neutral language csc accepts; MSBuild still localizes to it.
				string compilerLanguage = uiLanguage;
				try {
					var culture = System.Globalization.CultureInfo.GetCultureInfo(uiLanguage);
					if (!culture.IsNeutralCulture && culture.Parent != System.Globalization.CultureInfo.InvariantCulture)
						compilerLanguage = culture.Parent.Name;
				} catch (Exception) {
					// Keep the original language if it is not a resolvable culture.
				}
				command.Environment["DOTNET_CLI_UI_LANGUAGE"] = compilerLanguage;
			}
			// The LibreWPF SDK compiles a tiny native Win32-compat shim with `cc` on macOS. With no
			// SDKROOT, clang falls back to its own SDK search order and picks the CommandLineTools
			// SDK, which on this toolchain carries architectures the installed linker rejects
			// ("MacOSX27.0.sdk ... error: unknown architecture") - so every LibreWPF.Sdk project's
			// build failed at that final shim step (the assembly itself is written earlier, which is
			// why the failure was easy to miss). Point the build child at Xcode's macOS SDK, the
			// same one `xcrun --sdk macosx --show-sdk-path` reports, so an in-IDE build matches a
			// shell `dotnet build` with SDKROOT exported. Only when the caller hasn't chosen one.
			if (OperatingSystem.IsMacOS()
				&& !(command.Environment.TryGetValue("SDKROOT", out var existingSdkRoot) && !string.IsNullOrEmpty(existingSdkRoot))) {
				var xcodeSdkRoot = MacOsSdkRoot.Value;
				if (!string.IsNullOrEmpty(xcodeSdkRoot))
					command.Environment["SDKROOT"] = xcodeSdkRoot;
			}
			return command;
		}

		static readonly Lazy<string> MacOsSdkRoot = new(TryGetMacOsSdkRoot);

		/// <summary>Xcode's current macOS SDK path, or null when xcrun/SDK are unavailable.</summary>
		static string TryGetMacOsSdkRoot()
		{
			try {
				var psi = new ProcessStartInfo("xcrun") {
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					CreateNoWindow = true
				};
				psi.ArgumentList.Add("--sdk");
				psi.ArgumentList.Add("macosx");
				psi.ArgumentList.Add("--show-sdk-path");
				using var process = Process.Start(psi);
				if (process == null)
					return null;
				var output = process.StandardOutput.ReadToEnd().Trim();
				process.StandardError.ReadToEnd();
				process.WaitForExit(5000);
				return process.ExitCode == 0 && Directory.Exists(output) ? output : null;
			} catch {
				return null;
			}
		}

		/// <summary>
		/// Resolves a project's assembly references by running MSBuild's own `ResolveReferences`
		/// target in a child process and reading back the `ReferencePath` items.
		///
		/// Out of process for the same load-bearing reason as <see cref="BuildAsync"/>: an
		/// in-process MSBuild cannot run SDK tasks, because a hosted engine resolves SDKs and tasks
		/// against the CURRENT process's runtime location, and this app's own
		/// Microsoft.Build.Framework is older than the tasks the selected SDK ships
		/// (MSB4062 - see doc/technotes/msbuild.md). Plain evaluation never executes a task, which
		/// is why Solution Explorer's in-process evaluation has always worked and this has not.
		///
		/// This used to return only <paramref name="additionalReferences"/>, i.e. nothing, and the
		/// consequences were not confined to the project browser: RoslynWorkspaceHelper falls back
		/// to the host runtime's trusted platform assemblies when this comes back empty, so every
		/// C#/VB project compiled against roughly three references. Measured on
		/// tests/fixtures/SampleTestProject - 3 references instead of 179, every xunit type
		/// reported as CS0246, and the resulting snapshot persisted to .od/roslyn-tfm-cache with
		/// `References: []`, which then looked like a cache bug rather than a missing target.
		/// </summary>
		public IList<ReferenceProjectItem> ResolveAssemblyReferences(
			MSBuildBasedProject baseProject,
			ReferenceProjectItem[] additionalReferences = null, bool resolveOnlyAdditionalReferences = false,
			bool logErrorsToOutputPad = true)
		{
			var results = new List<ReferenceProjectItem>();
			if (additionalReferences != null)
				results.AddRange(additionalReferences);
			// The .NET SDK's MSBuild cannot run the targets of a project that another one builds.
			if (resolveOnlyAdditionalReferences || baseProject is not { IsBuiltByDotNet: true })
				return results;

			try {
				foreach (var path in RunResolveReferences(baseProject, InnerBuildTargetFramework(baseProject), recordTargetFramework: null)) {
					// Include is the assembly's simple name, matching what a hand-written
					// <Reference Include="..."/> would carry; the resolved path goes in HintPath,
					// which is what RoslynWorkspaceHelper.GetMetadataReferences reads.
					var item = new ReferenceProjectItem(baseProject, Path.GetFileNameWithoutExtension(path)) {
						HintPath = path
					};
					results.Add(item);
				}
			} catch (Exception ex) {
				// Never throw out of reference resolution: an unresolvable project must degrade to
				// "no references" (the previous behaviour) rather than break project loading.
				LoggingService.Warn("ResolveAssemblyReferences failed for "
					+ baseProject.FileName + ": " + ex.Message);
			}
			return results;
		}

		/// <summary>
		/// The TargetFramework to pin when a project declares <c>TargetFrameworks</c> (plural) with a
		/// single entry. Its unpinned evaluation is the multi-targeting outer build, which has no
		/// ResolveReferences target: such a project failed with MSB4057 on every solution open (3 of
		/// OpenDevelop.Mvp's projects) and reached Roslyn with no resolved references at all. Null
		/// when the project already evaluates to a single TargetFramework.
		/// </summary>
		static string InnerBuildTargetFramework(MSBuildBasedProject project)
		{
			if (!string.IsNullOrWhiteSpace(project.GetEvaluatedProperty("TargetFramework")))
				return null;
			var frameworks = project.GetEvaluatedProperty("TargetFrameworks");
			if (string.IsNullOrWhiteSpace(frameworks))
				return null;
			return frameworks.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(framework => framework.Trim())
				.FirstOrDefault(framework => framework.Length > 0);
		}

		/// <summary>
		/// One `dotnet msbuild` for many projects. A generated traversal project first runs every
		/// project's ResolveReferences in parallel (-m), then asks each project again: those calls
		/// are answered from MSBuild's results cache, and only they can label their outputs with the
		/// requesting project - an item that came from a ProjectReference carries the REFERENCED
		/// project in MSBuildSourceProjectFile, so grouping by that metadata misattributes it.
		/// Measured on 12 OpenDevelop projects: 14.1 s one process each, 1.1 s batched, with
		/// identical reference sets per project.
		/// </summary>
		public IReadOnlyDictionary<MSBuildBasedProject, IReadOnlyList<string>> ResolveAssemblyReferencePaths(IReadOnlyList<MSBuildBasedProject> projects)
		{
			projects = projects?.Where(project => project.IsBuiltByDotNet).ToList();
			if (projects == null || projects.Count == 0 || !WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild))
				return new Dictionary<MSBuildBasedProject, IReadOnlyList<string>>();
			// MSBuild's NuGet SDK resolver reads the msbuild-sdks pins of the global.json above the
			// ENTRY project, for every project in the build. A traversal in the temp directory
			// therefore resolved Sdk="OpenAvalon.Sdk" to a version none of these projects pins (and
			// brought back NETSDK1047 for 53 of them). One batch per global.json directory, each
			// started from that directory, resolves exactly what each project's own build does.
			// The batches are independent processes, so they run side by side.
			return ReferenceResolutionBatch.ResolveInGlobalJsonBatches(projects, project => project.FileName.ToString(), ResolveAssemblyReferencePathsFrom);
		}

		Dictionary<MSBuildBasedProject, IReadOnlyList<string>> ResolveAssemblyReferencePathsFrom(string globalJsonDirectory, IReadOnlyList<MSBuildBasedProject> projects)
		{
			var result = new Dictionary<MSBuildBasedProject, IReadOnlyList<string>>();
			// In the solution's .od folder (or, for a batch with its own global.json, next to that
			// global.json) so the SDK resolver sees the right global.json. Removed again afterwards,
			// together with .od itself when this created it, so nothing is left in a repository that
			// does not ignore it.
			string scratch = ReferenceResolutionBatch.ScratchDirectory(projects[0].ParentSolution?.FileName?.ToString(), globalJsonDirectory);
			bool createdScratch = !Directory.Exists(scratch);
			string traversal = Path.Combine(scratch, "resolve-references-" + Guid.NewGuid().ToString("N") + ".proj");
			string analyzersTargets = Path.ChangeExtension(traversal, ".analyzers.targets");
			try {
				Directory.CreateDirectory(scratch);
				// One process means one SDK. A batch with a project that needs another one (net11.0 on a
				// pre-release SDK 11) is resolved one by one instead, each project with its own SDK.
				if (projects.Any(project => DotNetSdkService.ResolveSdkForProject(project) is { IsDefault: false }))
					return null;
				var requests = projects.Select(project => (Project: project, File: project.FileName.ToString(), TargetFramework: InnerBuildTargetFramework(project),
					OriginalCustomAfter: project.GetEvaluatedProperty("CustomAfterMicrosoftCommonTargets"))).ToList();
				if (ResolvedAnalyzerPaths.Enabled)
					File.WriteAllText(analyzersTargets, ReferenceResolutionBatch.AnalyzersTargetsContent);
				var solution = projects[0].ParentSolution;
				File.WriteAllText(traversal, ReferenceResolutionBatch.CreateResolveReferencesTraversal(
					requests.Select(r => (r.File, r.TargetFramework, r.OriginalCustomAfter)).ToList(),
					ResolvedAnalyzerPaths.Enabled ? analyzersTargets : null,
					requests.Select(r => DesignTimeConfiguration(r.Project)).ToList(),
					solution == null ? null : SolutionConfigurationContents.For(solution, solution.ActiveConfiguration)));

				var command = CreateDotnetCommand();
				command.Arguments.Add("msbuild");
				command.Arguments.Add(traversal);
				command.Arguments.Add("--nologo");
				command.Arguments.Add("-m:" + ResolveNodeCount());
				command.Arguments.Add("-t:Resolve");
				command.Arguments.Add("-getItem:ODReferencePath");
				if (ResolvedAnalyzerPaths.Enabled)
					command.Arguments.Add("-getItem:ODAnalyzerPath");
				MakeEphemeral(command);
				AddToolsetProperties(command);
				using var process = command.Start();
				int timeout = Math.Min(600_000, ResolveReferencesTimeoutMilliseconds + 2_000 * projects.Count);
				if (!process.TryReadToEnd(timeout, out string stdout, out string stderr)) {
					LoggingService.Warn("Batched ResolveReferences timed out for " + projects.Count + " projects; resolving them one by one.");
					return null;
				}
				var items = ReferenceResolutionBatch.ParseLabelledReferencePaths(stdout);
				if (items == null) {
					LoggingService.Warn("Batched ResolveReferences produced no item list (exit " + process.Exit.Result + "); resolving one by one. "
						+ FirstLine(stderr.Length > 0 ? stderr : stdout));
					return null;
				}
				var analyzers = ReferenceResolutionBatch.ParseLabelledItems(stdout, "ODAnalyzerPath");
				string diagnostics = stdout + "\n" + stderr;
				foreach (var request in requests) {
					items.TryGetValue(request.File, out var paths);
					var errors = ErrorLinesFor(diagnostics, request.File);
					if ((paths == null || paths.Count == 0) && errors.Length > 0) {
						LoggingService.Warn("ResolveAssemblyReferences (batched) failed for " + request.File + ". " + FirstLine(errors));
						ReferenceResolutionDiagnostics.Failed(request.File, errors);
						result[request.Project] = Array.Empty<string>();
					} else {
						ReferenceResolutionDiagnostics.Succeeded(request.File);
						result[request.Project] = (IReadOnlyList<string>)paths ?? Array.Empty<string>();
						if (analyzers != null || !ResolvedAnalyzerPaths.Enabled)
							ResolvedAnalyzerPaths.Record(request.File,
								analyzers != null && analyzers.TryGetValue(request.File, out var projectAnalyzers) ? projectAnalyzers : new List<string>());
					}
				}
				return result;
			} catch (Exception ex) {
				LoggingService.Warn("Batched ResolveReferences failed: " + ex.Message + "; resolving one by one.");
				return null;
			} finally {
				try {
					File.Delete(traversal);
					File.Delete(analyzersTargets);
					if (createdScratch && !Directory.EnumerateFileSystemEntries(scratch).Any())
						Directory.Delete(scratch);
				} catch { }
			}
		}

		/// <summary>The project's active configuration as a build passes it: no Platform for Any CPU.</summary>
		static (string Configuration, string Platform) DesignTimeConfiguration(MSBuildBasedProject project)
		{
			var active = project.ActiveConfiguration;
			return (active.Configuration, active.Platform == "AnyCPU" ? null : active.Platform);
		}

		/// <summary>
		/// The configuration properties of a build, for reference resolution: without them MSBuild looks
		/// for the assemblies of project references in the default configuration's output folder.
		/// </summary>
		static IReadOnlyList<string> DesignTimeArguments(MSBuildBasedProject project)
		{
			var (configuration, platform) = DesignTimeConfiguration(project);
			var arguments = new List<string> { "-p:Configuration=" + configuration };
			if (!string.IsNullOrEmpty(platform))
				arguments.Add("-p:Platform=" + platform);
			var solution = project.ParentSolution;
			if (solution != null)
				arguments.Add(SolutionConfigurationContents.ToArgument(
					SolutionConfigurationContents.For(solution, solution.ActiveConfiguration)));
			return arguments;
		}

		/// <summary>
		/// For a child that answers one question and exits (reference resolution): no MSBuild server and
		/// no reusable worker nodes may outlive it. Both are designed to persist after the client exits,
		/// and for dotnet/aspire's 471 projects the server kept 4 GB of caches alive after the IDE had
		/// closed, which on a 7 GB machine ended in the kernel's OOM killer. User builds keep node reuse,
		/// which makes the next build faster.
		/// </summary>
		static void MakeEphemeral(DotnetCommand command)
		{
			command.Arguments.Add("-nodeReuse:false");
			command.Environment["MSBUILDDISABLENODEREUSE"] = "1";
			command.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
		}

		static int ResolveNodeCount() =>
			int.TryParse(Environment.GetEnvironmentVariable("OD_RESOLVE_NODES"), out var nodes) && nodes > 0
				? nodes : Math.Max(1, Math.Min(4, Environment.ProcessorCount));

		/// <summary>MSBuild error lines attributed to <paramref name="projectFile"/>: either starting
		/// with its path or carrying it as the trailing [project] marker.</summary>
		static string ErrorLinesFor(string output, string projectFile)
		{
			var lines = output.Split('\n')
				.Where(line => line.Contains(": error ", StringComparison.Ordinal)
				               && (line.TrimStart().StartsWith(projectFile, StringComparison.OrdinalIgnoreCase)
				                   || line.Contains("[" + projectFile + "]", StringComparison.OrdinalIgnoreCase)))
				.Select(line => line.Trim());
			return string.Join("\n", lines);
		}

		/// <summary>One slice of a multi-targeted project: ResolveReferences pinned to that TFM.</summary>
		public IReadOnlyList<string> ResolveReferences(MSBuildBasedProject project, string targetFramework)
		{
			if (project is not { IsBuiltByDotNet: true } || string.IsNullOrEmpty(targetFramework))
				return Array.Empty<string>();
			var file = project.FileName.ToString();
			try {
				return RunResolveReferences(project, targetFramework, recordTargetFramework: targetFramework).ToArray();
			} catch (Exception ex) {
				LoggingService.Warn("Reference resolution failed for " + file + " (" + targetFramework + "): " + ex.Message);
			}
			return Array.Empty<string>();
		}

		public void WriteCompilerOptionsFile(MSBuildBasedProject project, string targetFramework)
		{
			if (!project.IsBuiltByDotNet || !WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild))
				return;
			string file = project.FileName.ToString();
			try {
				var command = CreateDotnetCommand(DotNetSdkService.ResolveSdkForProject(project));
				command.Arguments.Add("msbuild");
				command.Arguments.Add(file);
				command.Arguments.Add("--nologo");
				command.Arguments.Add("-m:1");
				command.Arguments.Add("-v:q");
				foreach (var property in ReferenceResolutionBatch.GlobalProperties)
					command.Arguments.Add("-p:" + property);
				command.Arguments.Add("-t:GenerateMSBuildEditorConfigFile");
				if (!string.IsNullOrEmpty(targetFramework))
					command.Arguments.Add("-p:TargetFramework=" + targetFramework);
				foreach (var argument in DesignTimeArguments(project))
					command.Arguments.Add(argument);
				MakeEphemeral(command);
				AddToolsetProperties(command);
				using var process = command.Start();
				if (!process.TryReadToEnd(ResolveReferencesTimeoutMilliseconds, out string stdout, out string stderr))
					LoggingService.Warn("Writing the compiler options timed out for " + file);
				else if (process.Exit.Result != 0)
					LoggingService.Warn("Writing the compiler options failed for " + file + ". " + FirstLine(stderr.Length > 0 ? stderr : stdout));
			} catch (Exception ex) {
				LoggingService.Warn("Writing the compiler options failed for " + file + ": " + ex.Message);
			}
		}

		/// <param name="recordTargetFramework">The slice the resolved analyzers are recorded for: null when the
		/// caller asked for the project as a whole (whatever inner TFM <paramref name="targetFramework"/> pins).</param>
		static IEnumerable<string> RunResolveReferences(MSBuildBasedProject project, string targetFramework, string recordTargetFramework)
		{
			string file = project.FileName.ToString();
			string framework = targetFramework ?? project.GetEvaluatedProperty("TargetFramework");
			var sdk = DotNetSdkService.ResolveSdkForProject(project);
			var arguments = DesignTimeArguments(project);
			bool workload = WorkloadEvaluation.AppliesTo(project, framework);
			var references = RunResolveReferences(file, targetFramework, sdk, recordTargetFramework, arguments, workload, null, out bool notRestoredForRuntime);
			// A build for an iOS device restores for ios-arm64 only, while the project's default is the simulator. Resolving for
			// what was restored gives the same references; without it the project has none until something restores it again.
			if (notRestoredForRuntime && WorkloadEvaluation.IsWorkloadFramework(framework)
			    && WorkloadEvaluation.RestoredRuntimeIdentifier(AssetsFile(project), framework) is { } runtimeIdentifier) {
				LoggingService.Info("Resolving the references of " + file + " for " + runtimeIdentifier + ", which it was restored for.");
				references = RunResolveReferences(file, targetFramework, sdk, recordTargetFramework, arguments, workload, runtimeIdentifier, out notRestoredForRuntime);
				// A restore has written the default back in between.
				if (notRestoredForRuntime)
					references = RunResolveReferences(file, targetFramework, sdk, recordTargetFramework, arguments, workload, null, out _);
			}
			return references;
		}

		static string AssetsFile(MSBuildBasedProject project)
			=> project.GetEvaluatedProperty("ProjectAssetsFile") is { Length: > 0 } file ? Path.Combine(project.Directory.ToString(), file) : null;

		static IEnumerable<string> RunResolveReferences(string projectFileName, string targetFramework, DotNetSdkService.SdkChoice sdk,
			string recordTargetFramework, IReadOnlyList<string> configurationArguments, bool workload, string runtimeIdentifier, out bool notRestoredForRuntime)
		{
			notRestoredForRuntime = false;
			if (!WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild))
				return Array.Empty<string>();
			var command = CreateDotnetCommand(sdk);
			command.Arguments.Add("msbuild");
			command.Arguments.Add(projectFileName);
			command.Arguments.Add("--nologo");
			command.Arguments.Add("-m:1");
			foreach (var property in ReferenceResolutionBatch.GlobalProperties)
				command.Arguments.Add("-p:" + property);
			command.Arguments.Add("-t:ResolveReferences");
			if (!string.IsNullOrEmpty(targetFramework))
				command.Arguments.Add("-p:TargetFramework=" + targetFramework);
			if (!string.IsNullOrEmpty(runtimeIdentifier))
				command.Arguments.Add("-p:RuntimeIdentifier=" + runtimeIdentifier);
			foreach (var argument in configurationArguments)
				command.Arguments.Add(argument);
			// -getItem makes MSBuild print the requested item list as JSON on stdout and suppresses
			// normal build output, so no log parsing is involved.
			command.Arguments.Add("-getItem:ReferencePath");
			// The same run resolves the analyzers and source generators (ResolvePackageAssets,
			// ResolveTargetingPackAssets); evaluation never has them. Recorded for the language service.
			if (ResolvedAnalyzerPaths.Enabled)
				command.Arguments.Add("-getItem:Analyzer");
			if (workload) {
				command.Arguments.Add("-getItem:" + string.Join(",", WorkloadEvaluation.ItemTypes));
				command.Arguments.Add("-getProperty:" + string.Join(",", WorkloadEvaluation.PropertyNames));
			}
			MakeEphemeral(command);
			AddToolsetProperties(command);

			// Blocking here is safe even on the UI thread (no continuation is posted back to the dispatcher), but slow: callers on the
			// UI thread are a bug in their own right (doc/technotes/msbuild.md).
			using var process = command.Start();
			if (!process.TryReadToEnd(ResolveReferencesTimeoutMilliseconds, out string stdout, out string stderr)) {
				LoggingService.Warn("ResolveAssemblyReferences timed out for " + projectFileName);
				ReferenceResolutionDiagnostics.Failed(projectFileName, "error MSB0000: timed out after " + ResolveReferencesTimeoutMilliseconds / 1000 + " s");
				return Array.Empty<string>();
			}
			int exitCode = process.Exit.Result;
			if (exitCode != 0) {
				notRestoredForRuntime = stdout.Contains("NETSDK1047", StringComparison.Ordinal) || stderr.Contains("NETSDK1047", StringComparison.Ordinal);
				// A project that has never been restored legitimately fails here. Warn rather than
				// throw, and keep the message in the log where a "why are there no references"
				// investigation will find it.
				LoggingService.Warn("ResolveAssemblyReferences exited " + exitCode + " for "
					+ projectFileName + ". " + FirstLine(stderr.Length > 0 ? stderr : stdout));
				ReferenceResolutionDiagnostics.Failed(projectFileName, stdout + "\n" + stderr);
				return Array.Empty<string>();
			}
			ReferenceResolutionDiagnostics.Succeeded(projectFileName);
			WorkloadEvaluation.Record(projectFileName, recordTargetFramework, workload ? WorkloadEvaluation.Parse(stdout) : null);
			ResolvedAnalyzerPaths.Record(projectFileName, recordTargetFramework, MSBuildGetItemOutput.ParseItemIdentities(stdout, "Analyzer"));
			// Android's resource assembly comes relative to the project.
			string directory = Path.GetDirectoryName(projectFileName);
			return MSBuildGetItemOutput.ParseItemIdentities(stdout, "ReferencePath").Select(path => Path.GetFullPath(path, directory)).ToArray();
		}

		static string FirstLine(string text)
		{
			if (string.IsNullOrEmpty(text))
				return string.Empty;
			int newline = text.IndexOf('\n');
			return (newline < 0 ? text : text.Substring(0, newline)).Trim();
		}

		const int ResolveReferencesTimeoutMilliseconds = 120_000;

		/// <summary>
		/// Set by <see cref="BuildEngine"/> on a project's options once a single up-front
		/// <see cref="RestoreAsync"/> has restored it with the same global properties; the build then
		/// passes --no-restore instead of restoring again. Never forwarded to MSBuild.
		/// </summary>
		internal const string RestoredUpFrontProperty = "_OpenDevelopRestoredUpFront";

		/// <summary>
		/// The global properties a restore/build of <paramref name="options"/> passes, as one string.
		/// Two option sets with the same key restore identically.
		/// </summary>
		internal static string GlobalPropertiesKey(ProjectBuildOptions options)
		{
			var arguments = new List<string>();
			AddGlobalProperties(arguments, options);
			return string.Join("\n", arguments);
		}

		/// <summary>
		/// Restores <paramref name="solutionOrProject"/> (and, as dotnet restore always does, everything
		/// it references) once, with the global properties of <paramref name="options"/>. Output goes to
		/// the build log as plain messages; a failure is not a build error, because every project
		/// then simply restores itself as part of its own build.
		/// </summary>
		internal async Task<bool> RestoreAsync(string solutionOrProject, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, CancellationToken cancellationToken)
		{
			try {
				// Inside the try: with no supported SDK this throws, and the contract here is that a
				// restore that cannot run returns false (each project's own build then reports it).
				var choice = DefaultChoice();
				// Before the child-process setup: with no usable SDK that throws, and that is the
				// build whose output most needs to say what was (not) found.
				feedbackSink?.ReportMessage(new RichText(DotNetSdkService.DescribeChoiceForOutput(choice)));
				var command = CreateDotnetCommand(choice);
				command.Arguments.Add("restore");
				command.Arguments.Add(solutionOrProject);
				command.Arguments.Add("--nologo");
				AddGlobalProperties(command.Arguments, options);
				AddToolsetProperties(command);
				using var process = command.Start();
				// IBuildFeedbackSink is explicitly thread-safe. Report each line when the child
				// emits it so the Restore output channel is useful while a slow NuGet restore is
				// still running, not only after the process has exited.
				void Report(string line) => feedbackSink?.ReportMessage(new RichText(line));
				// A superseding restore must not run concurrently with this process and race it
				// while both write the same obj/project.assets.json graph.
				return await process.ReadLinesAsync(Report, Report, cancellationToken) == 0;
			} catch (OperationCanceledException) {
				throw;
			} catch (Exception ex) {
				LoggingService.Warn("Up-front restore of " + solutionOrProject + " failed to run: " + ex.Message);
				feedbackSink?.ReportMessage(new RichText(ex.Message));
				return false;
			}
		}

		/// <summary>
		/// For what evaluates also the projects another MSBuild builds: a solution's restore, or a project that refers to such a one.
		/// </summary>
		static void AddToolsetProperties(DotnetCommand command)
		{
			foreach (var property in SD.ProjectService.CurrentSolution?.Projects.OfType<MSBuildBasedProject>().SelectMany(p => p.ToolsetProperties) ?? [])
				command.Environment[property.Key] = property.Value;
		}

		static void AddGlobalProperties(List<string> arguments, ProjectBuildOptions options)
		{
			// The IDE builds one project at a time, in dependency order. BuildingInsideVisualStudio
			// makes MSBuild only ask ProjectReferences for their output path instead of building
			// them. It also drops their Configuration and Platform unless they are listed in
			// CurrentSolutionConfigurationContents, so that property has to be passed too.
			arguments.Add("-p:BuildingInsideVisualStudio=true");
			// ...but BuildingInsideVisualStudio also makes _ComputeNonExistentFileProperty add a
			// nonexistent output to CoreCompile (Visual Studio's host compiler does its own change
			// detection), so every build recompiled and rewrote the assembly, and every dependent
			// then rebuilt too. The legacy in-process engine overrode that target with an empty one
			// (MSBuildEngineWorker); its condition also requires UseHostCompilerIfAvailable, so
			// turning that off restores MSBuild's incremental compile the same way.
			arguments.Add("-p:UseHostCompilerIfAvailable=false");
			// -p:Configuration rather than -c: `dotnet restore` rejects -c, and both verbs must pass
			// identical global properties for the up-front restore to stand in for a build's own.
			if (!string.IsNullOrEmpty(options.Configuration)) {
				arguments.Add("-p:Configuration=" + options.Configuration);
			}
			if (!string.IsNullOrEmpty(options.Platform) && options.Platform != "AnyCPU") {
				arguments.Add("-p:Platform=" + options.Platform);
			}
			if (options.Properties != null) {
				foreach (var kv in options.Properties.OrderBy(kv => kv.Key, StringComparer.Ordinal)) {
					if (kv.Key == RestoredUpFrontProperty)
						continue;
					// XML: it has to be escaped, and it can be longer than a command line.
					if (kv.Key == SolutionConfigurationContents.PropertyName) {
						arguments.Add(SolutionConfigurationContents.ToArgument(kv.Value));
						continue;
					}
					arguments.Add($"-p:{kv.Key}={kv.Value}");
				}
			}
		}

		/// <summary>
		/// Builds <paramref name="projects"/> in ONE MSBuild process (`-m`), as `dotnet build` of a
		/// solution does, and records each one that succeeded with the fast up-to-date check, so
		/// the per-project builds that follow skip it. Ten `dotnet build` processes side by side
		/// each repeat evaluation and reference resolution and contend for the CPU: a project
		/// that builds in 3-5 s alone took 15-45 s that way (doc/technotes/fast-mode.md).
		///
		/// The projects come in dependency waves and are built with exactly the global properties of
		/// a per-project build (BuildingInsideVisualStudio included, so MSBuild does not build
		/// references itself): each wave in parallel, after the one before it. Letting MSBuild
		/// follow ProjectReferences instead built a project referenced with different global
		/// properties twice at once into the same output (MC1000 on ICSharpCode.Core.Presentation).
		/// Output lines reach <paramref name="reportLine"/> and diagnostics <paramref name="reportError"/>
		/// while the build runs, attributed by the project MSBuild appends to each one. Returns the
		/// projects that built and those that failed with an error of their own; any other failed
		/// one is built again on its own. Never throws.
		/// </summary>
		public async Task<(ISet<IProject> Built, ISet<IProject> FailedWithErrors)> BuildInOneProcessAsync(string solutionFile, IReadOnlyList<IReadOnlyList<IProject>> waves, ProjectBuildOptions options,
			Action<string> reportLine, Action<IProject, BuildError> reportError, CancellationToken cancellationToken)
		{
			var built = new HashSet<IProject>();
			var failedWithErrors = new HashSet<IProject>();
			var nothing = ((ISet<IProject>)built, (ISet<IProject>)failedWithErrors);
			// The traversal must sit under the global.json its projects use (msbuild-sdks pins are
			// read from the entry project's directory); others keep the per-project path.
			string globalJsonDirectory = ReferenceResolutionBatch.GlobalJsonDirectory(solutionFile);
			bool SameGlobalJson(IProject project) => string.Equals(ReferenceResolutionBatch.GlobalJsonDirectory(project.FileName.ToString()), globalJsonDirectory, StringComparison.Ordinal);
			// One process means one SDK. If any project here needs another one (net11.0 built with a
			// pre-release SDK 11) - or its SDK cannot even be determined because its evaluation throws -
			// the one-process build is skipped altogether. Leaving just that project out is not enough:
			// its dependents would be compiled here before it is built anywhere. Every project is then
			// built on its own, in dependency order, each with its own SDK.
			bool OnDefaultSdk(IProject project)
			{
				try {
					return DotNetSdkService.ResolveSdkForProject(project) is not { IsDefault: false };
				} catch (Exception) {
					return false;
				}
			}
			if (waves.SelectMany(wave => wave).Where(SameGlobalJson).Any(project => !OnDefaultSdk(project)))
				return nothing;
			var includedWaves = waves.Select(wave => wave.Where(SameGlobalJson).ToList()).Where(wave => wave.Count > 0).ToList();
			var included = includedWaves.SelectMany(wave => wave).ToList();
			if (included.Count == 0)
				return nothing;
			try {
				if (VisualStudioBuildTools.LacksLanguageOf(included.Select(project => project.FileName.ToString())))
					return nothing;
			} catch (InvalidOperationException) {
				return nothing; // No usable MSBuild: each project's own build says so.
			}
			// The traversal names each project by its real path (symlinks resolved), and MSBuild reports
			// diagnostics and results under that name; map both spellings back to the project.
			var realPathOf = included.ToDictionary(project => project, project => RealPath(project.FileName.ToString()));
			var realDirectoryOf = included.ToDictionary(project => project, project => RealPath(project.Directory.ToString()));
			var byFile = new Dictionary<string, IProject>(StringComparer.OrdinalIgnoreCase);
			foreach (var project in included) {
				byFile[project.FileName.ToString()] = project;
				byFile[realPathOf[project]] = project;
			}
			string ReportedPath(IProject project, string path)
			{
				// The traversal must use the real path, but BuildError paths are navigation targets.
				// Return to the spelling through which the project was opened, so this agrees with
				// per-project builds and locates an existing, possibly unsaved editor document.
				string realDirectory = realDirectoryOf[project];
				string realPrefix = realDirectory.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
					? realDirectory : realDirectory + Path.DirectorySeparatorChar;
				if (!path.StartsWith(realPrefix, StringComparison.OrdinalIgnoreCase))
					return path;
				return Path.Combine(project.Directory.ToString(), path.Substring(realPrefix.Length));
			}
			var withErrors = new HashSet<IProject>();
			var seenDiagnostics = new HashSet<string>(StringComparer.Ordinal);
			string scratch = ReferenceResolutionBatch.ScratchDirectory(solutionFile, globalJsonDirectory);
			bool createdScratch = !Directory.Exists(scratch);
			string id = Guid.NewGuid().ToString("N");
			string traversal = Path.Combine(scratch, "build-" + id + ".proj");
			// Results go to a file, not -getItem: that switches the console log off, and with it
			// the diagnostics streamed below.
			string resultFile = Path.Combine(scratch, "build-" + id + ".results");
			var buildStartedUtc = DateTime.UtcNow;
			try {
				Directory.CreateDirectory(scratch);
				File.WriteAllText(traversal, CreateBuildTraversal(includedWaves.Select(wave => (IReadOnlyList<string>)wave.Select(project => realPathOf[project]).ToList()).ToList()));
				var choice = DefaultChoice();
				reportLine(DotNetSdkService.DescribeChoiceForOutput(choice));
				var command = CreateDotnetCommand(choice);
				command.Arguments.Add("msbuild");
				command.Arguments.Add(traversal);
				command.Arguments.Add("--nologo");
				command.Arguments.Add("-m:" + Environment.ProcessorCount);
				command.Arguments.Add("-t:BuildAll");
				command.Arguments.Add("-v:m");
				command.Arguments.Add("-clp:NoSummary");
				command.Arguments.Add("-p:ODResultFile=" + resultFile);
				// Restore is a separate step here (BuildEngine restores up front, or each project
				// restores in its own build); a traversal has nothing of its own to restore.
				AddGlobalProperties(command.Arguments, options);
				var started = Stopwatch.StartNew();
				var stdout = new StringBuilder();
				var stderr = new StringBuilder();
				// The output threads only queue lines; they are reported on the caller's thread (see the
				// loop below). Reporting them straight from the output threads, a few hundred at a
				// time, hung the IDE: the UI thread blocked for good on a lock in Visual.GetDpi.
				var pending = new System.Collections.Concurrent.ConcurrentQueue<(string Line, StringBuilder Buffer)>();
				void OnLine(string line, StringBuilder buffer)
				{
					lock (buffer)
						buffer.AppendLine(line);
					reportLine(line);
					var trimmed = line.Trim();
					var match = BuildOutputDiagnostics.Match(trimmed);
					if (!match.Success)
						return;
					var owner = BuildOutputDiagnostics.ProjectOf(trimmed);
					if (!byFile.TryGetValue(owner, out var project))
						return;
					lock (seenDiagnostics) {
						if (!seenDiagnostics.Add(BuildOutputDiagnostics.Key(trimmed, match)))
							return;
						var error = BuildOutputDiagnostics.CreateError(ReportedPath(project, BuildOutputDiagnostics.FileOf(trimmed, match)), match);
						// A restore problem is not final: the traversal restores nothing, and the
						// project's own build (which restores) may well succeed.
						if (!error.IsWarning && !IsRestoreError(match.Groups["code"].Value))
							withErrors.Add(project);
						reportError(project, error);
					}
				}
				void Drain()
				{
					while (pending.TryDequeue(out var item))
						OnLine(item.Line, item.Buffer);
				}
				using var process = command.Start();
				var exited = process.ReadLinesAsync(line => pending.Enqueue((line, stdout)), line => pending.Enqueue((line, stderr)), cancellationToken);
				// No token for the delay: a cancelled one ends at once, and this would spin until the process has ended.
				while (await Task.WhenAny(exited, Task.Delay(200)) != exited)
					Drain();
				int exitCode = await exited;
				Drain();
				var results = ParseBuildResults(resultFile);
				var trace = Environment.GetEnvironmentVariable("OD_ONE_PROCESS_TRACE");
				if (!string.IsNullOrEmpty(trace)) {
					File.AppendAllText(trace, "== " + DateTime.Now + " exit " + exitCode + " stdout lines " + stdout.ToString().Split('\n').Length
						+ "\nresults:\n" + (File.Exists(resultFile) ? File.ReadAllText(resultFile) : "(none)")
						+ "\nwithErrors: " + string.Join(", ", withErrors.Select(p => p.Name))
						+ "\nincluded: " + string.Join(", ", included.Select(p => p.FileName.ToString())) + "\n"
						+ "stdout head:\n" + string.Join("\n", stdout.ToString().Split('\n').Take(40)) + "\n");
				}
				if (results == null) {
					LoggingService.Warn("One-process build produced no result list (exit " + exitCode + "); building one by one. " + FirstLine(stderr.Length > 0 ? stderr.ToString() : stdout.ToString()));
					return nothing;
				}
				foreach (var project in included) {
					if (results.TryGetValue(realPathOf[project], out var ok) && ok) {
						FastUpToDateCheck.Succeeded(project, options, buildStartedUtc);
						built.Add(project);
					} else {
						FastUpToDateCheck.Forget(project);
						if (withErrors.Contains(project))
							failedWithErrors.Add(project);
						reportLine(project.Name + " failed in the one-process build ("
							+ (results.ContainsKey(realPathOf[project]) ? "result false" : "no result")
							+ (withErrors.Contains(project) ? ", errors reported" : ", no errors of its own") + ")");
					}
				}
				reportLine("Built " + built.Count + "/" + included.Count + " projects in one MSBuild process in " + started.ElapsedMilliseconds + " ms.");
				PerfTimeline.Mark(PerfTimeline.Build, "built-in-one-process", built.Count + "/" + included.Count + " in " + started.ElapsedMilliseconds + "ms");
				return (built, failedWithErrors);
			} catch (OperationCanceledException) {
				throw;
			} catch (Exception ex) {
				LoggingService.Warn("One-process build failed: " + ex.Message + "; building one by one.");
				return nothing;
			} finally {
				try {
					File.Delete(traversal);
					File.Delete(resultFile);
					if (createdScratch && !Directory.EnumerateFileSystemEntries(scratch).Any())
						Directory.Delete(scratch);
				} catch { }
			}
		}

		static bool IsRestoreError(string code) =>
			code.StartsWith("NU", StringComparison.OrdinalIgnoreCase)
			|| code is "NETSDK1004" or "NETSDK1005" or "NETSDK1047";

		static string CreateBuildTraversal(IReadOnlyList<IReadOnlyList<string>> waves)
		{
			string Escape(string value) => System.Security.SecurityElement.Escape(value);
			var text = new StringBuilder();
			text.AppendLine("<Project>");
			var calls = new List<string>();
			int index = 0;
			for (int w = 0; w < waves.Count; w++) {
				foreach (var file in waves[w]) {
					// Results-cache hits after the waves; MSBuildLastTaskResult says whether it built.
					// ErrorAndContinue, not true (= WarnAndContinue): that turns the errors into
					// warnings and MSBuildLastTaskResult into true, so a failed project was recorded
					// as built. A project of a wave that never ran gets no line, and so is built on
					// its own afterwards (or skipped there, when one of its dependencies failed).
					text.AppendLine("  <Target Name=\"B" + index + "\" Condition=\"'$(ODWave" + w + "Ran)' == 'true'\">");
					text.AppendLine("    <MSBuild Projects=\"" + Escape(file) + "\" Targets=\"Build\" ContinueOnError=\"ErrorAndContinue\" />");
					text.AppendLine("    <WriteLinesToFile File=\"$(ODResultFile)\" Lines=\"$(MSBuildLastTaskResult)|" + Escape(file) + "\" />");
					text.AppendLine("  </Target>");
					calls.Add("B" + index++);
				}
			}
			// The waves are their own target and the result targets follow it through
			// DependsOnTargets: a target run by CallTarget does not see properties its caller set.
			text.AppendLine("  <Target Name=\"BuildAll\" DependsOnTargets=\"Waves;" + string.Join(";", calls) + "\" />");
			text.AppendLine("  <Target Name=\"Waves\">");
			for (int w = 0; w < waves.Count; w++) {
				// After a failure the later waves are not started: they hold its dependents (or would
				// be built against outputs that are about to be rebuilt).
				string condition = w == 0 ? "" : " Condition=\"'$(ODFailed)' != 'true'\"";
				text.AppendLine("    <MSBuild Projects=\"" + string.Join(";", waves[w].Select(Escape)) + "\" Targets=\"Build\" BuildInParallel=\"true\" ContinueOnError=\"ErrorAndContinue\"" + condition + " />");
				text.AppendLine("    <PropertyGroup" + condition + "><ODWave" + w + "Ran>true</ODWave" + w + "Ran><ODFailed Condition=\"'$(MSBuildLastTaskResult)' == 'false'\">true</ODFailed></PropertyGroup>");
			}
			text.AppendLine("  </Target>");
			text.AppendLine("</Project>");
			return text.ToString();
		}

		/// <summary>
		/// <paramref name="path"/> with every symbolic link along it resolved. A project reached through
		/// a symlinked directory (on macOS /var and /tmp are links to /private/...) is restored under
		/// its real path, so project.assets.json records its ProjectReferences by real path; built from
		/// a traversal under the linked path, those references no longer match and drop out of the
		/// .deps.json - an executable then fails to load its own referenced projects at run time.
		/// A per-project `dotnet build` does not show this.
		/// </summary>
		internal static string RealPath(string path)
		{
			try {
				var full = Path.GetFullPath(path);
				var root = Path.GetPathRoot(full) ?? "";
				var current = root;
				foreach (var part in full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries)) {
					current = Path.Combine(current, part);
					FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
					if (info.LinkTarget != null) {
						var target = info.ResolveLinkTarget(returnFinalTarget: true);
						if (target != null)
							current = RealPath(target.FullName);
					}
				}
				return current;
			} catch (Exception) {
				return path;
			}
		}

		/// <summary>The traversal's "succeeded|project file" lines, or null if it wrote none.</summary>
		static Dictionary<string, bool> ParseBuildResults(string resultFile)
		{
			if (!File.Exists(resultFile))
				return null;
			var results = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			foreach (var line in File.ReadAllLines(resultFile)) {
				int bar = line.IndexOf('|');
				if (bar > 0)
					results[line.Substring(bar + 1)] = string.Equals(line.Substring(0, bar), "true", StringComparison.OrdinalIgnoreCase);
			}
			return results;
		}

		public async Task<bool> BuildAsync(IProject project, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, CancellationToken cancellationToken, IEnumerable<string> additionalTargetFiles = null)
		{
			if (FastUpToDateCheck.IsUpToDate(project, options, out var notUpToDate)) {
				feedbackSink.ReportMessage(new RichText(project.Name + " is up to date; skipped (fast up-to-date check)."));
				PerfTimeline.Mark(PerfTimeline.Build, "project-up-to-date", project.Name);
				return true;
			}
			if (options.Target == BuildTarget.Build)
				LoggingService.Debug("Fast up-to-date check: building " + project.Name + " (" + notUpToDate + ")");
			var buildStartedUtc = DateTime.UtcNow;
			// Choosing the SDK reads the project's evaluated TargetFramework(s), which re-evaluates a
			// dirty project and can throw for any reason a project load can (a removed import after a
			// branch switch, an IOException). Report that as a build error: the caller is async void and
			// an escaping exception would end the process. An unloaded project keeps its own handling.
			DotNetSdkService.SdkChoice sdkChoice;
			try {
				sdkChoice = DotNetSdkService.ResolveSdkForProject(project);
			} catch (ObjectDisposedException) {
				throw;
			} catch (Exception ex) {
				feedbackSink.ReportError(new BuildError(project.FileName.ToString(), "Could not determine the .NET SDK to build this project with: " + ex.Message));
				return false;
			}
			// One line per project would bury the Output pad; the whole-solution paths report the
			// default SDK once, and a project built under a different one says so itself.
			if (sdkChoice is { IsDefault: false })
				feedbackSink.ReportMessage(new RichText(project.Name + ": " + DotNetSdkService.DescribeChoiceForOutput(sdkChoice)));
			DotnetCommand command;
			try {
				command = CreateDotnetCommand(sdkChoice);
			} catch (InvalidOperationException ex) {
				// No supported SDK: report through the sink. The caller (BuildEngine.DoStartBuild) is
				// async void and would take the whole process down on an unhandled exception.
				feedbackSink.ReportError(new BuildError(project.FileName.ToString(), ex.Message));
				return false;
			}
			command.Arguments.Add(TargetToVerb(options.Target));
			command.Arguments.Add(project.FileName.ToString());
			command.Arguments.Add("--nologo");
			if (options.Target == BuildTarget.Rebuild)
				command.Arguments.Add("--no-incremental");
			// Keep the child MSBuild graph inside a single node. The IDE already orchestrates builds
			// at the project level, and .NET SDK 10.0.301 on macOS can crash ResolvePackageFileConflicts
			// while parallelizing multi-target SDK projects that include net462.
			command.Arguments.Add("-m:1");
			if (options.Properties != null && options.Properties.ContainsKey(RestoredUpFrontProperty)
			    && options.Target != BuildTarget.Clean)
				command.Arguments.Add("--no-restore");
			AddGlobalProperties(command.Arguments, options);

			var outputLines = new List<string>();
			bool success;
			try {
				void Collect(string line)
				{
					lock (outputLines)
						outputLines.Add(line);
				}
				var started = Stopwatch.StartNew();
				using (var process = command.Start()) {
					success = await process.ReadLinesAsync(Collect, Collect, cancellationToken) == 0;
					PerfTimeline.Mark(PerfTimeline.Build, "project-built",
						project.Name + " " + started.ElapsedMilliseconds + "ms " + (success ? "ok" : "failed"));
				}
				if (success && options.Target != BuildTarget.Clean)
					FastUpToDateCheck.Succeeded(project, options, buildStartedUtc);
				else
					FastUpToDateCheck.Forget(project);
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				// A cancelled build is not a project error: BuildEngine reports the cancellation itself. Reporting
				// the exception text ("A task was canceled.") here put a stale error on the project in the Error List.
				FastUpToDateCheck.Forget(project);
				return false;
			} catch (Exception ex) {
				feedbackSink.ReportError(new BuildError(project.FileName.ToString(), ex.Message));
				return false;
			}

			List<string> lines;
			lock (outputLines)
				lines = outputLines;

			foreach (string line in lines)
				feedbackSink.ReportMessage(new RichText(line));
			var diagnostics = BuildOutputDiagnostics.Read(lines);
			foreach (var diagnostic in diagnostics)
				feedbackSink.ReportError(diagnostic);

			if (!success && diagnostics.Count == 0) {
				// Build failed but nothing matched the diagnostic-line regex (e.g. the dotnet host
				// itself couldn't be started, or output uses a format the regex doesn't cover) -
				// still surface something instead of a silent, unexplained failure.
				feedbackSink.ReportError(new BuildError(project.FileName.ToString(),
					"Build failed (exit code non-zero); see build output for details."));
			}

			return success;
		}

		/// <remarks>A rebuild is a build with --no-incremental, which runs the target Rebuild.</remarks>
		static string TargetToVerb(BuildTarget target) => target == BuildTarget.Clean ? "clean" : "build";
	}
}
