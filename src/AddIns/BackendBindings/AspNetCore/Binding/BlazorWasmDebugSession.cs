using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>
/// One "debug" run of a standalone Blazor WebAssembly project: its development server, started WITHOUT a managed debugger,
/// plus an isolated browser attached through the Blazor debug proxy.
/// <para>
/// The development server is only a static file host and the proxy launcher; there is no server-side code to debug. Running it under
/// the managed debugger is actively harmful: the debugger makes the runtime pause at startup, and the debug proxy the server
/// launches inherits that setting and never starts (the browser connection then fails with HTTP 500).
/// </para>
/// <para>
/// The session ends when the server exits, when the browser is closed, when the solution closes or the IDE exits, or when a new
/// session replaces it. Each ending stops the other half: no orphaned browser, server or profile directory.
/// </para>
/// </summary>
internal sealed class BlazorWasmDebugSession : IAsyncDisposable
{
	static readonly object currentGate = new();
	static BlazorWasmDebugSession current;

	readonly Process server;
	int serverProcessId;
	readonly BrowserDebugLifecycle browser = new();
	readonly IProjectService projectService;
	readonly TaskCompletionSource stoppedSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
	int stopped;

	BlazorWasmDebugSession(Process server, IProjectService projectService)
	{
		this.server = server;
		this.projectService = projectService;
	}


	/// <summary>Completes when the whole session has been torn down.</summary>
	public Task Stopped => stoppedSource.Task;

	/// <summary>Starts the server and, in the background, the browser. Replaces any session still running.</summary>
	/// <param name="output">Receives the server's console output and status lines (the Debug output channel).</param>
	/// <param name="projectService">Whose SolutionClosing ends the session; the IDE's project service when null.</param>
	/// <param name="projectDirectory">The project's directory; breakpoints in files below it are bound in the browser. Null: no IDE debugging, only the browser.</param>
	public static BlazorWasmDebugSession Start(ProcessStartInfo serverStartInfo, AspNetCoreLaunchProfile profile, string browserExecutable, Action<string> output, IProjectService projectService = null, string projectDirectory = null, string proxyAssembly = null)
	{
		if (serverStartInfo is null)
			throw new ArgumentNullException(nameof(serverStartInfo));
		if (profile is null)
			throw new ArgumentNullException(nameof(profile));
		if (output is null)
			throw new ArgumentNullException(nameof(output));
		StopCurrentAsync().GetAwaiter().GetResult();

		serverStartInfo.UseShellExecute = false;
		serverStartInfo.RedirectStandardOutput = true;
		serverStartInfo.RedirectStandardError = true;
		serverStartInfo.CreateNoWindow = true;
		var process = new Process { StartInfo = serverStartInfo, EnableRaisingEvents = true };
		var session = new BlazorWasmDebugSession(process, projectService ?? SD.ProjectService);
		void Print(object sender, DataReceivedEventArgs e) { if (e.Data != null) output(e.Data + "\n"); }
		process.OutputDataReceived += Print;
		process.ErrorDataReceived += Print;
		process.Exited += (_, _) => _ = session.StopAsync();
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		session.serverProcessId = process.Id;
		output("> Blazor development server started without a managed debugger (pid " + process.Id + ").\n");

		lock (currentGate)
			current = session;
		session.projectService.SolutionClosing += session.OnSolutionClosing;
		AppDomain.CurrentDomain.ProcessExit += session.OnProcessExit;
		_ = session.StartBrowserAsync(profile, browserExecutable, output, projectDirectory, serverStartInfo.FileName, proxyAssembly);
		return session;
	}

	/// <summary>Stops the running session, if any. Used by a replacing start, DevFlow and tests.</summary>
	public static Task StopCurrentAsync()
	{
		BlazorWasmDebugSession session;
		lock (currentGate)
			session = current;
		return session?.StopAsync() ?? Task.CompletedTask;
	}

	async Task StartBrowserAsync(AspNetCoreLaunchProfile profile, string browserExecutable, Action<string> output, string projectDirectory, string dotnet, string proxyAssembly)
	{
		try {
			await browser.StartAsync(async cancellationToken => {
				var profileDirectory = Path.Combine(Path.GetTempPath(), "OpenDevelop-blazor-" + Guid.NewGuid().ToString("N"));
				try {
					await UrlReadiness.WaitAsync(profile.GetBrowserUrl(), cancellationToken).ConfigureAwait(false);
					var port = BrowserDebugPortAllocator.FindFreePort();
					if (!BlazorBrowserDebugLauncher.TryCreate(browserExecutable, proxyAssembly == null ? profile.GetBrowserUrl() : "about:blank", profileDirectory, port, out var startInfo))
						throw new InvalidOperationException("Unable to prepare the browser launch.");
					var endpoint = new Uri("http://127.0.0.1:" + port);
					BlazorBrowserDebugRuntime runtime;
					bool navigate = proxyAssembly != null;
					try {
						runtime = proxyAssembly == null
							? await BlazorBrowserDebugRuntime.StartBlazorAsync(startInfo, endpoint, profile, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false)
							: await BlazorBrowserDebugRuntime.StartDirectBlazorAsync(startInfo, endpoint, dotnet, proxyAssembly, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
					} catch (Exception ex) when (proxyAssembly == null && projectDirectory != null && (ex is System.Net.WebSockets.WebSocketException or System.Net.Http.HttpRequestException)) {
						output("> The development server offers no .NET debug proxy (" + ex.Message + "); debugging the page's JavaScript only.\n");
						port = BrowserDebugPortAllocator.FindFreePort();
						navigate = true;
						if (!BlazorBrowserDebugLauncher.TryCreate(browserExecutable, "about:blank", profileDirectory, port, out startInfo))
							throw new InvalidOperationException("Unable to prepare the browser launch.");
						runtime = await BlazorBrowserDebugRuntime.StartPageAsync(startInfo, new Uri("http://127.0.0.1:" + port), TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
					}
					var isolated = new IsolatedBrowserSession(runtime, profileDirectory);
					if (projectDirectory != null) {
						try {
							var client = await BlazorDebugClient.AttachAsync(runtime.Session, cancellationToken).ConfigureAwait(false);
							isolated.Debugger = await BlazorIdeDebugSession.StartAsync(client, projectDirectory, () => _ = StopAsync()).ConfigureAwait(false);
							if (navigate) await runtime.Session.Domains.NavigateAsync(profile.GetBrowserUrl()).ConfigureAwait(false);
						} catch {
							await isolated.DisposeAsync().ConfigureAwait(false);
							throw;
						}
					}
					// Closing the browser window is how the user ends the session; it also ends when we dispose the browser ourselves,
					// which StopAsync tolerates because it is idempotent.
					_ = isolated.Closed.ContinueWith(_ => StopAsync(), TaskScheduler.Default);
					return isolated;
				} catch {
					await IsolatedBrowserSession.DeleteProfileAsync(profileDirectory).ConfigureAwait(false);
					throw;
				}
			}).ConfigureAwait(false);
			output("> Browser attached through the Blazor debug proxy; breakpoints in the project's files are active. Close the browser or Stop to end.\n");
		} catch (OperationCanceledException) {
			// Stopped while starting: nothing to report.
		} catch (Exception ex) {
			AddInLog.Log.Warn("Unable to start Blazor browser debugging: " + ex.Message);
			output("> Unable to attach the browser: " + ex.Message + "\n");
			await StopAsync().ConfigureAwait(false);
		}
	}

	/// <summary>Stops the browser, then the server. Idempotent; later callers wait for the first to finish.</summary>
	public async Task StopAsync()
	{
		if (Interlocked.Exchange(ref stopped, 1) != 0) {
			await stoppedSource.Task.ConfigureAwait(false);
			return;
		}
		try {
			projectService.SolutionClosing -= OnSolutionClosing;
			AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
			lock (currentGate) {
				if (ReferenceEquals(current, this))
					current = null;
			}
			try { await browser.StopAsync().ConfigureAwait(false); }
			catch (Exception ex) { AddInLog.Log.Warn("Unable to stop the Blazor debug browser: " + ex.Message); }
			KillServer();
			server.Dispose();
		} finally {
			stoppedSource.TrySetResult();
		}
	}

	public ValueTask DisposeAsync() => new(StopAsync());

	void OnSolutionClosing(object sender, SolutionClosingEventArgs e) => StopAsync().GetAwaiter().GetResult();

	/// <summary>IDE exit: tear both halves down (browser, profile directory, server) before the process ends, within a bounded wait.</summary>
	internal void OnProcessExit(object sender, EventArgs e)
	{
		AddInLog.Log.Info("The IDE is exiting: stopping the Blazor debug session.");
		try { Task.Run(StopAsync).Wait(TimeSpan.FromSeconds(10)); }
		catch (Exception ex) { AddInLog.Log.Warn("Unable to stop the Blazor debug session on exit: " + ex.Message); }
		KillServer();
	}

	void KillServer()
	{
		try {
			if (!server.HasExited) {
				server.Kill(entireProcessTree: true);
				server.WaitForExit(5000);
			}
		} catch (InvalidOperationException) {
		} catch (System.ComponentModel.Win32Exception) {
		}
	}

	public int ServerProcessId => serverProcessId;
}
