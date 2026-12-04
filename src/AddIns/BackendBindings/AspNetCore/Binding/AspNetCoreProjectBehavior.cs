using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>Layers launchSettings-aware execution on the existing C# project binding.</summary>
	public sealed class AspNetCoreProjectBehavior : ProjectBehavior
	{
		readonly BrowserDebugLifecycle blazorDebug = new();
		int blazorStartGeneration;

		public override bool IsStartable => true;

		public override void Start(bool withDebugging)
		{
			var profile = GetProfile();
			if (withDebugging && profile.LaunchBrowser && !string.IsNullOrWhiteSpace(profile.InspectUri)
				&& profile.GetBrowserUrl() is { Length: > 0 } && ChromiumExecutableLocator.FindInstalled() is { Length: > 0 } browser) {
				StartWithBlazorBrowserDebugging(profile, browser);
				return;
			}
			base.Start(withDebugging);
			if (profile.LaunchBrowser && profile.GetBrowserUrl() is { Length: > 0 } url)
				_ = OpenBrowserWhenReadyAsync(url);
		}

		void StartWithBlazorBrowserDebugging(AspNetCoreLaunchProfile profile, string browser)
		{
			// Only the newest start may unsubscribe the shared handler; an older start that fails late must not orphan a newer browser.
			var generation = Interlocked.Increment(ref blazorStartGeneration);
			// Subscribe before starting so a quick stop cannot be missed; "-=" first keeps it a single subscription.
			SD.Debugger.DebugStopped -= OnDebugStopped;
			SD.Debugger.DebugStopped += OnDebugStopped;
			var debugStarting = false;
			void OnDebugStarting(object sender, EventArgs args) => debugStarting = true;
			SD.Debugger.DebugStarting += OnDebugStarting;
			try {
				base.Start(withDebugging: true);
			} catch {
				UnsubscribeIfCurrent(generation);
				throw;
			} finally {
				SD.Debugger.DebugStarting -= OnDebugStarting;
			}
			if (!debugStarting) {
				// The debugger declined to start (for example one is already running): behave as without browser debugging.
				UnsubscribeIfCurrent(generation);
				if (profile.GetBrowserUrl() is { Length: > 0 } url)
					_ = OpenBrowserWhenReadyAsync(url);
				return;
			}
			_ = StartBlazorBrowserAsync(profile, browser, generation);
		}

		void UnsubscribeIfCurrent(int generation)
		{
			if (generation == Volatile.Read(ref blazorStartGeneration))
				SD.Debugger.DebugStopped -= OnDebugStopped;
		}

		async Task StartBlazorBrowserAsync(AspNetCoreLaunchProfile profile, string browser, int generation)
		{
			try {
				await blazorDebug.StartAsync(async cancellationToken => {
					var profileDirectory = Path.Combine(Path.GetTempPath(), "OpenDevelop-blazor-" + Guid.NewGuid().ToString("N"));
					try {
						await WaitForUrlAsync(profile.GetBrowserUrl(), cancellationToken).ConfigureAwait(false);
						var port = BrowserDebugPortAllocator.FindFreePort();
						if (!BlazorBrowserDebugLauncher.TryCreate(browser, profile.GetBrowserUrl(), profileDirectory, port, out var startInfo))
							throw new InvalidOperationException("Unable to prepare the Blazor browser launch.");
						var runtime = await BlazorBrowserDebugRuntime.StartBlazorAsync(startInfo, new Uri("http://127.0.0.1:" + port), profile, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
						return new IsolatedBrowserSession(runtime, profileDirectory);
					} catch {
						IsolatedBrowserSession.DeleteProfile(profileDirectory);
						throw;
					}
				}).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				// Superseded or stopped while starting: nothing to report.
			} catch (Exception ex) {
				LoggingService.Warn("Unable to start Blazor browser debugging: " + ex.Message);
				UnsubscribeIfCurrent(generation);
			}
		}

		async void OnDebugStopped(object sender, EventArgs e)
		{
			SD.Debugger.DebugStopped -= OnDebugStopped;
			try { await blazorDebug.StopAsync().ConfigureAwait(false); }
			catch (Exception ex) { LoggingService.Warn("Unable to stop Blazor browser debugging: " + ex.Message); }
		}

		/// <summary>A running debug browser plus the throw-away profile directory it owns.</summary>
		sealed class IsolatedBrowserSession : IAsyncDisposable
		{
			readonly BlazorBrowserDebugRuntime runtime;
			readonly string profileDirectory;

			public IsolatedBrowserSession(BlazorBrowserDebugRuntime runtime, string profileDirectory)
			{
				this.runtime = runtime;
				this.profileDirectory = profileDirectory;
			}

			public async ValueTask DisposeAsync()
			{
				try { await runtime.DisposeAsync().ConfigureAwait(false); }
				finally { DeleteProfile(profileDirectory); }
			}

			public static void DeleteProfile(string directory)
			{
				if (!string.IsNullOrWhiteSpace(directory))
					try { Directory.Delete(directory, recursive: true); } catch { }
			}
		}

		public override ProcessStartInfo CreateStartInfo()
		{
			try
			{
				var profile = GetProfile();
				if (BlazorWebAssemblyDevServer.TryCreate(Project.FileName.ToString(), Project.OutputAssemblyFullPath.ToString(), profile, out var blazorStartInfo)) {
					// Tools > Options decides the SDK; the startup SDK is the only fallback, never an inherited DOTNET_HOST_PATH or PATH dotnet.
					var sdkRoot = DotNetSdkService.SelectedSdkRootPath;
					var selectedDotnet = string.IsNullOrWhiteSpace(sdkRoot)
						? DotNetSdkService.ResolveStartupSdkForInProcessHosting()?.DotnetExecutablePath
						: Path.Combine(sdkRoot, "dotnet" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
					if (string.IsNullOrWhiteSpace(selectedDotnet) || !File.Exists(selectedDotnet))
						throw new ProjectStartException("The .NET SDK selected in Tools > Options was not found (" + (selectedDotnet ?? "no SDK selected") + "). Choose an installed SDK there.");
					blazorStartInfo.FileName = selectedDotnet;
					return blazorStartInfo;
				}
				return AspNetCoreLaunchCommand.Create(Project.FileName.ToString(), profile);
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

		/// <summary>
		/// A client for "is the app listening yet?" probes. For a loopback URL the certificate is not validated: the probe sends
		/// nothing sensitive, and an untrusted ASP.NET Core development certificate must not read as "not ready".
		/// </summary>
		static HttpClient CreateReadinessClient(string url)
		{
			var handler = new HttpClientHandler();
			if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
				handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
			return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(1) };
		}

		static async Task OpenBrowserWhenReadyAsync(string url)
		{
			using var client = CreateReadinessClient(url);
			for (var attempt = 0; attempt < 300; attempt++)
			{
				await Task.Delay(100).ConfigureAwait(false);
				try
				{
					using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
					Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
					return;
				}
				catch (HttpRequestException) { }
				catch (TaskCanceledException) { }
			}
			LoggingService.Warn("ASP.NET Core started, but its launch URL did not become reachable: " + url);
		}

		static async Task WaitForUrlAsync(string url, CancellationToken cancellationToken)
		{
			using var client = CreateReadinessClient(url);
			for (var attempt = 0; attempt < 300; attempt++) {
				try { using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); return; }
				catch (HttpRequestException) { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
				catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
			}
			throw new InvalidOperationException("ASP.NET Core launch URL did not become reachable: " + url);
		}
	}

	/// <summary>Recognizes SDK-style web projects without relying on legacy project-type GUIDs.</summary>
	public sealed class AspNetCoreProjectCondition : IConditionEvaluator
	{
		public bool IsValid(object owner, Condition condition)
		{
			var project = owner as IProject ?? ProjectService.CurrentProject;
			if (project?.FileName == null || !File.Exists(project.FileName.ToString())) return false;
			try
			{
				var root = XDocument.Load(project.FileName.ToString()).Root;
				if (root == null) return false;
				var sdk = ((string)root.Attribute("Sdk") ?? string.Empty) + ";" +
					string.Join(";", root.Elements().Where(e => e.Name.LocalName == "Sdk").Select(e => (string)e.Attribute("Name")));
				if (sdk.Split(';').Any(s => s.Trim().StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))) return true;
				return root.Descendants().Where(e => e.Name.LocalName == "PackageReference")
					.Select(e => (string)e.Attribute("Include") ?? (string)e.Attribute("Update"))
					.Any(p => p != null && p.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase));
			}
			catch
			{
				return false;
			}
		}
	}
}
