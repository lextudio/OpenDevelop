using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.AspNetCore;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>Layers launchSettings-aware execution on the existing C# project binding.</summary>
	public sealed class AspNetCoreProjectBehavior : ProjectBehavior
	{
		readonly BrowserDebugLifecycle blazorDebug = new();
		int blazorStartGeneration;

		public override bool IsStartable => true;

		// True only while Start runs a debugger launch: CreateStartInfo then names the built assembly instead of `dotnet run`. It is
		// scoped to that call, so other callers of CreateStartInfo (Run Without Debugging, profiler, coverage) keep `dotnet run`.
		bool launchingUnderDebugger;

		void StartBase(bool withDebugging)
		{
			launchingUnderDebugger = withDebugging;
			try { base.Start(withDebugging); }
			finally { launchingUnderDebugger = false; }
		}

		// F5 starts through Hot Reload whenever it is enabled; that path reads CreateStartInfo() too, so it needs the same debugger-launch scope.
		public override void StartWithHotReload(bool withDebugging)
		{
			// A page with JavaScript breakpoints needs the second (browser) session, which only Start sets up.
			if (withDebugging && (BlazorWebAssemblyDevServer.IsStandaloneWebAssemblyProject(Project.FileName.ToString())
				|| GetReferencedProjects(Project).Any(project => BlazorDebugProxy.TargetMajor(project.Directory.ToString(), ProjectTargetFrameworkService.GetActiveTargetFramework(project)) != 0)
				|| BrowserDebug.Starter != null && HasScriptBreakpoints())) {
				Start(true);
				return;
			}
			launchingUnderDebugger = withDebugging;
			try { base.StartWithHotReload(withDebugging); }
			finally { launchingUnderDebugger = false; }
			AspNetCoreLaunchProfile profile;
			try { profile = GetProfile(); }
			catch (ProjectStartException) { return; } // the start itself has reported it
			OpenBrowser(profile);
		}

		public override void Start(bool withDebugging)
		{
			var profile = GetProfile();
			bool standalone = BlazorWebAssemblyDevServer.IsStandaloneWebAssemblyProject(Project.FileName.ToString());
			var projects = withDebugging ? GetReferencedProjects(Project) : Array.Empty<IProject>();
			var wasmProject = projects.FirstOrDefault(project => BlazorDebugProxy.TargetMajor(project.Directory.ToString(), ProjectTargetFrameworkService.GetActiveTargetFramework(project)) != 0);
			string wasmDirectory = wasmProject?.Directory.ToString();
			int targetMajor = wasmProject == null ? 0 : BlazorDebugProxy.TargetMajor(wasmDirectory, ProjectTargetFrameworkService.GetActiveTargetFramework(wasmProject));
			string proxy = targetMajor == 11 ? BlazorDebugProxy.Resolve(wasmDirectory) : null;
			var route = BlazorDebugProxy.Choose(standalone, targetMajor, proxy, !string.IsNullOrWhiteSpace(profile.InspectUri));
			// The IDE debugs one page at a time: in a run of several startup projects the first that wants it gets it, and the pages
			// of the others open in the ordinary browser.
			bool mayDebugPage = true;
			if (withDebugging && route != BlazorDebugProxy.Route.NotBlazor) {
				if (route == BlazorDebugProxy.Route.UnsupportedStandalone) {
					ReportStartFailure("Blazor browser debugging requires a restored .NET 10 or .NET 11 WebAssembly project.");
					return;
				}
				if (route == BlazorDebugProxy.Route.ProxyMissing) {
					ReportStartFailure("The restored .NET 11 WebAssembly debug proxy was not found.");
					return;
				}
				ProcessStartInfo devServer;
				try {
					devServer = CreateBlazorDevServerStartInfo(profile);
				} catch (Exception ex) {
					ReportStartFailure(ex.Message);
					return;
				}
				var browserUrl = profile.GetBrowserUrl();
				var browser = profile.LaunchBrowser && browserUrl.Length > 0 ? ChromiumExecutableLocator.FindInstalled() : null;
				if (!string.IsNullOrEmpty(browser) && !(mayDebugPage = TryTakePageDebugger()))
					browser = null;
				if (devServer != null && !string.IsNullOrEmpty(browser)) {
					StartStandaloneBlazorSession(devServer, profile, browser, proxy);
					return;
				}
				// A standalone Blazor WebAssembly server has nothing managed to debug, and under the debugger its proxy never starts:
				// without a debug browser it simply runs undebugged.
				if (devServer != null) {
					RunWithoutDebugger(profile);
					return;
				}
				if (!string.IsNullOrEmpty(browser)) {
					StartWithBlazorBrowserDebugging(profile, browser, proxy);
					return;
				}
			}
			// JavaScript breakpoints in a server-rendered app (MVC, Razor Pages, Blazor Server): the managed debugger runs the server,
			// and a second session debugs the page it serves in an isolated browser.
			if (withDebugging && profile.LaunchBrowser && profile.GetBrowserUrl() is { Length: > 0 } pageUrl
				&& mayDebugPage && BrowserDebug.Starter is { } pageStarter && HasScriptBreakpoints() && TryTakePageDebugger()) {
				StartWithPageDebugging(pageUrl, pageStarter);
				return;
			}
			StartBase(withDebugging);
			OpenBrowser(profile);
		}

		static void OpenBrowser(AspNetCoreLaunchProfile profile)
		{
			if (profile.LaunchBrowser && profile.GetBrowserUrl() is { Length: > 0 } url)
				_ = OpenBrowserWhenReadyAsync(url);
		}

		bool TryTakePageDebugger()
		{
			if (StartupRun.TryTakePageDebugger())
				return true;
			BaseDebuggerService.PrintDebugMessage("> " + Project.Name + ": its page is not debugged, because another startup project's page is.\n");
			return false;
		}

		/// <summary>Starts under the debugger. Whether it took the program: as the first one, or beside others of the same run.</summary>
		bool StartUnderDebugger()
		{
			bool accepted = false;
			int joined = StartupRun.JoinedCount;
			void OnDebugStarting(object sender, EventArgs args) => accepted = true;
			SD.Debugger.DebugStarting += OnDebugStarting;
			try {
				StartBase(withDebugging: true);
			} finally {
				SD.Debugger.DebugStarting -= OnDebugStarting;
			}
			return accepted || StartupRun.JoinedCount != joined;
		}

		static readonly string[] ScriptExtensions = { ".js", ".mjs", ".jsx", ".ts", ".tsx" };

		bool HasScriptBreakpoints()
		{
			string directory = Project.Directory.ToString().TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			return SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks.Any(b => b is ICSharpCode.SharpDevelop.Editor.Bookmarks.IBreakpointBookmark { IsEnabled: true }
				&& b.FileName != null && b.FileName.ToString().StartsWith(directory, StringComparison.OrdinalIgnoreCase)
				&& ScriptExtensions.Contains(Path.GetExtension(b.FileName.ToString()), StringComparer.OrdinalIgnoreCase)));
		}

		void StartWithPageDebugging(string url, Func<LaunchConfiguration, string, Task> starter)
		{
			if (!StartUnderDebugger()) {
				_ = OpenBrowserWhenReadyAsync(url);
				return;
			}
			SD.Debugger.DebugStopped -= OnPageDebugStopped;
			SD.Debugger.DebugStopped += OnPageDebugStopped;
			string directory = Project.Directory.ToString();
			var configuration = new LaunchConfiguration(Project.Name + " (browser)", "chrome", "launch", null, Array.Empty<string>(), Array.Empty<string>(),
				null, new Dictionary<string, string>(), url, null, Path.Combine(directory, "wwwroot"), 0);
			_ = Task.Run(async () => {
				try {
					await UrlReadiness.WaitAsync(url, CancellationToken.None).ConfigureAwait(false);
					await starter(configuration, directory).ConfigureAwait(false);
				} catch (Exception ex) {
					AddInLog.Log.Warn("Unable to start the page debugger: " + ex.Message);
					BaseDebuggerService.PrintDebugMessage("Unable to attach the browser debugger: " + ex.Message + "\n");
				}
			});
		}

		// The page belongs to the run of the server: stopping the managed debugger ends it.
		static void OnPageDebugStopped(object sender, EventArgs e)
		{
			SD.Debugger.DebugStopped -= OnPageDebugStopped;
			SD.MainThread.InvokeAsyncAndForget(() => ExternalDebugSessions.Current?.Stop());
		}

		void RunWithoutDebugger(AspNetCoreLaunchProfile profile)
		{
			StartBase(withDebugging: false);
			if (profile.LaunchBrowser && profile.GetBrowserUrl() is { Length: > 0 } url)
				_ = OpenBrowserWhenReadyAsync(url);
		}

		/// <summary>
		/// A standalone Blazor WebAssembly project: its development server has no server-side code to debug, and running it under the
		/// managed debugger breaks the debug proxy it launches (the proxy inherits the debugger's pause-at-startup setting). So it
		/// runs without a debugger, together with the isolated browser, as one session.
		/// </summary>
		void StartStandaloneBlazorSession(ProcessStartInfo devServer, AspNetCoreLaunchProfile profile, string browser, string proxy)
		{
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return;
			}
			BaseDebuggerService.ActivateDebugCategory();
			try {
				BlazorWasmDebugSession.Start(devServer, profile, browser, BaseDebuggerService.PrintDebugMessage, projectDirectory: Project.Directory.ToString(), proxyAssembly: proxy);
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				ReportStartFailure("Unable to start the Blazor development server: " + ex.Message);
			}
		}

		/// <summary>Reports a failure before any debugger exists the way a debugger-level failure is reported.</summary>
		static void ReportStartFailure(string message)
		{
			BaseDebuggerService.PrintDebugMessage("ERROR: " + message + "\n");
			BaseDebuggerService.ActivateDebugCategory();
		}

		void StartWithBlazorBrowserDebugging(AspNetCoreLaunchProfile profile, string browser, string proxy)
		{
			// Only the newest start may unsubscribe the shared handler; an older start that fails late must not orphan a newer browser.
			var generation = Interlocked.Increment(ref blazorStartGeneration);
			// Subscribe before starting so a quick stop cannot be missed; "-=" first keeps it a single subscription.
			SD.Debugger.DebugStopped -= OnDebugStopped;
			SD.Debugger.DebugStopped += OnDebugStopped;
			bool accepted;
			try {
				accepted = StartUnderDebugger();
			} catch {
				UnsubscribeIfCurrent(generation);
				throw;
			}
			if (!accepted) {
				// The debugger declined to start (for example one is already running): behave as without browser debugging.
				UnsubscribeIfCurrent(generation);
				if (profile.GetBrowserUrl() is { Length: > 0 } url)
					_ = OpenBrowserWhenReadyAsync(url);
				return;
			}
			string[] projectDirectories;
			try { projectDirectories = GetReferencedProjectDirectories(Project); }
			catch (Exception ex) {
				UnsubscribeIfCurrent(generation);
				AddInLog.Log.Warn("Unable to determine Blazor project directories: " + ex.Message);
				return;
			}
			if (generation == Volatile.Read(ref blazorStartGeneration))
				_ = StartBlazorBrowserAsync(profile, browser, generation, projectDirectories, proxy, GetSelectedDotnet());
		}

		void UnsubscribeIfCurrent(int generation)
		{
			if (generation == Volatile.Read(ref blazorStartGeneration))
				SD.Debugger.DebugStopped -= OnDebugStopped;
		}

		async Task StartBlazorBrowserAsync(AspNetCoreLaunchProfile profile, string browser, int generation, string[] projectDirectories, string proxy, string dotnet)
		{
			try {
				await blazorDebug.StartAsync(async cancellationToken => {
					if (generation != Volatile.Read(ref blazorStartGeneration))
						throw new OperationCanceledException();
					var profileDirectory = Path.Combine(Path.GetTempPath(), "OpenDevelop-blazor-" + Guid.NewGuid().ToString("N"));
					try {
						await UrlReadiness.WaitAsync(profile.GetBrowserUrl(), cancellationToken).ConfigureAwait(false);
						var port = BrowserDebugPortAllocator.FindFreePort();
						if (!BlazorBrowserDebugLauncher.TryCreate(browser, proxy == null ? profile.GetBrowserUrl() : "about:blank", profileDirectory, port, out var startInfo))
							throw new InvalidOperationException("Unable to prepare the Blazor browser launch.");
						var endpoint = new Uri("http://127.0.0.1:" + port);
						var runtime = proxy == null
							? await BlazorBrowserDebugRuntime.StartBlazorAsync(startInfo, endpoint, profile, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false)
							: await BlazorBrowserDebugRuntime.StartDirectBlazorAsync(startInfo, endpoint, dotnet, proxy, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
						var isolated = new IsolatedBrowserSession(runtime, profileDirectory);
						try {
							var client = await BlazorDebugClient.AttachAsync(runtime.Session, cancellationToken).ConfigureAwait(false);
							isolated.Debugger = await BlazorIdeDebugSession.StartAsync(client, projectDirectories, () => SD.MainThread.InvokeAsyncAndForget(() => SD.Debugger.Stop())).ConfigureAwait(false);
							if (proxy != null) await runtime.Session.Domains.NavigateAsync(profile.GetBrowserUrl()).ConfigureAwait(false);
							_ = isolated.Closed.ContinueWith(_ => SD.MainThread.InvokeAsyncAndForget(() => {
								if (generation == Volatile.Read(ref blazorStartGeneration) && SD.Debugger.IsDebugging) SD.Debugger.Stop();
							}), TaskScheduler.Default);
							return isolated;
						} catch {
							await isolated.DisposeAsync().ConfigureAwait(false);
							throw;
						}
					} catch {
						IsolatedBrowserSession.DeleteProfile(profileDirectory);
						throw;
					}
				}).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				// Superseded or stopped while starting: nothing to report.
			} catch (Exception ex) {
				AddInLog.Log.Warn("Unable to start Blazor browser debugging: " + ex.Message);
				BaseDebuggerService.PrintDebugMessage("Unable to attach the Blazor browser debugger: " + ex.Message + "\n");
				UnsubscribeIfCurrent(generation);
			}
		}

		static string[] GetReferencedProjectDirectories(IProject root) => GetReferencedProjects(root)
			.Where(project => project.Directory != null).Select(project => project.Directory.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

		static IProject[] GetReferencedProjects(IProject root)
		{
			var visited = new HashSet<IProject>();
			var pending = new Stack<IProject>();
			pending.Push(root);
			while (pending.Count > 0) {
				var project = pending.Pop();
				if (!visited.Add(project)) continue;
				foreach (var reference in project.GetItemsOfType(ItemType.ProjectReference).OfType<ProjectReferenceProjectItem>())
					if (reference.ReferencedProject is { } referenced) pending.Push(referenced);
			}
			return visited.Where(project => project.Directory != null).ToArray();
		}

		async void OnDebugStopped(object sender, EventArgs e)
		{
			Interlocked.Increment(ref blazorStartGeneration);
			SD.Debugger.DebugStopped -= OnDebugStopped;
			try { await blazorDebug.StopAsync().ConfigureAwait(false); }
			catch (Exception ex) { AddInLog.Log.Warn("Unable to stop Blazor browser debugging: " + ex.Message); }
		}

		public override ProcessStartInfo CreateStartInfo()
		{
			try
			{
				var profile = GetProfile();
				var devServer = CreateBlazorDevServerStartInfo(profile);
				if (devServer != null)
					return devServer;
				return AspNetCoreLaunchCommand.CreateForLaunch(Project.FileName.ToString(), profile, Project.OutputAssemblyFullPath?.ToString(), launchingUnderDebugger);
			}
			catch (ProjectStartException)
			{
				throw;
			}
			catch (Exception ex)
			{
				throw new ProjectStartException("Unable to create the ASP.NET Core launch command: " + ex.Message);
			}
		}

		/// <summary>The development-server start info of a standalone Blazor WebAssembly project, or null for any other project.</summary>
		ProcessStartInfo CreateBlazorDevServerStartInfo(AspNetCoreLaunchProfile profile)
		{
			if (!BlazorWebAssemblyDevServer.TryCreate(Project.FileName.ToString(), Project.OutputAssemblyFullPath.ToString(), profile, out var startInfo))
				return null;
			// Tools > Options decides the SDK; the startup SDK is the only fallback, never an inherited DOTNET_HOST_PATH or PATH dotnet.
			startInfo.FileName = GetSelectedDotnet();
			var root = Path.GetDirectoryName(startInfo.FileName);
			startInfo.Environment["DOTNET_ROOT"] = root;
			startInfo.Environment["PATH"] = root + Path.PathSeparator + (startInfo.Environment.TryGetValue("PATH", out var path) ? path : "");
			startInfo.Environment.Remove("DOTNET_HOST_PATH");
			startInfo.Environment.Remove("MSBuildSDKsPath");
			return startInfo;
		}

		static string GetSelectedDotnet()
		{
			var sdkRoot = DotNetSdkService.SelectedSdkRootPath;
			var selectedDotnet = string.IsNullOrWhiteSpace(sdkRoot)
				? DotNetSdkService.ResolveStartupSdkForInProcessHosting()?.DotnetExecutablePath
				: Path.Combine(sdkRoot, "dotnet" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
			if (string.IsNullOrWhiteSpace(selectedDotnet) || !File.Exists(selectedDotnet))
				throw new ProjectStartException("The .NET SDK selected in Tools > Options was not found (" + (selectedDotnet ?? "no SDK selected") + "). Choose an installed SDK there.");
			return selectedDotnet;
		}

		AspNetCoreLaunchProfile GetProfile()
		{
			var projectFile = Project.FileName.ToString();
			var projectDirectory = Path.GetDirectoryName(projectFile);
			var defaultNamespace = Project is MSBuildBasedProject msbuild
				? msbuild.GetEvaluatedProperty("RootNamespace") ?? msbuild.GetEvaluatedProperty("AssemblyName")
				: null;
			var provider = new AspNetCoreLaunchProfileProvider(projectDirectory, defaultNamespace ?? Path.GetFileNameWithoutExtension(projectFile));
			provider.LoadLaunchSettings();
			var preferredProfile = Project is MSBuildBasedProject p ? p.GetEvaluatedProperty("AspNetCoreLaunchProfile") : null;
			return provider.GetProfile(preferredProfile)
				?? throw new ProjectStartException("launchSettings.json contains no runnable Project or Executable profile.");
		}

		static async Task OpenBrowserWhenReadyAsync(string url)
		{
			using var client = UrlReadiness.CreateClient(url);
			for (var attempt = 0; attempt < 300; attempt++)
			{
				await Task.Delay(100).ConfigureAwait(false);
				try
				{
					using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
					ShellOpener.Current.OpenLink(url);
					return;
				}
				catch (HttpRequestException) { }
				catch (TaskCanceledException) { }
			}
			AddInLog.Log.Warn("ASP.NET Core started, but its launch URL did not become reachable: " + url);
		}
	}
}
