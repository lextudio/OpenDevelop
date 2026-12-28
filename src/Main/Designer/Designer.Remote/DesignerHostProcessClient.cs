// Shared out-of-process designer host client: spawns a child design host, connects the
// authenticated loopback control plane, pumps the child log, and provides the common
// invoke/timeout/dispose lifecycle used by every designer backend (WinForms today, WinUI/Uno
// today, WPF once isolated). Subclasses provide the child dll path, the launch command line
// (e.g. the designed project's runtimeconfig/depsfile) and the per-runtime method mapping.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using StreamJsonRpc;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>
	/// Owns one isolated designer child process. See doc/technotes/designer-common.md for the
	/// protocol this implements on the host side.
	/// </summary>
	public abstract class DesignerHostProcessClient : IDisposable, IAsyncDisposable
	{
		readonly StringBuilder childLog = new StringBuilder();
		readonly TimeSpan operationTimeout;
		// Null until the host has connected, and again after a start that failed in the handshake.
		volatile IDesignerHostConnection? connection;
		// Non-null while a start is under way: ending this client then ends the host that is being started.
		volatile CancellationTokenSource? starting;
		JsonRpc rpc = null!;
		/// <summary>The authenticated common handshake for the current child connection. Runtime
		/// adapters may read its optional capabilities, but must not replace the common validation.
		/// </summary>
		protected HostHandshake Handshake { get; set; } = null!;

		/// <summary>The capabilities the host reported in its handshake, or null before it connected.
		/// For callers that only hold a <see cref="DesignerHostProcessClient"/>.</summary>
		public DesignerCapabilities? HandshakeCapabilities => Handshake?.Capabilities;
		volatile bool disposing;
		IDesignerHostConnection? reportedHost;

		protected DesignerHostProcessClient(TimeSpan? operationTimeout = null)
		{
			this.operationTimeout = operationTimeout ?? TimeSpan.FromSeconds(30);
		}

		/// <summary>
		/// Starts every host whose client does not name a starter of its own. A child process, unless the application
		/// replaces it before the first host starts, because its platform cannot start programs.
		/// </summary>
		public static IDesignerHostStarter DefaultStarter { get; set; } = ProcessDesignerHostStarter.Instance;

		/// <summary>What starts this client's host.</summary>
		protected virtual IDesignerHostStarter Starter => DefaultStarter;

		/// <summary>The host's process id; 0 before it has connected, or when the starter does not know it.</summary>
		public int ProcessId => connection?.ProcessId ?? 0;
		/// <summary>Whether the host runs, as far as is known. The designers ask at every selection on the UI thread, so this does not ask the
		/// system: on Windows that is a wait in which other messages, and a whole layout with them, can run.</summary>
		public bool IsAlive => !disposing && connection is { Exited.IsCompleted: false };
		/// <summary>Not null when the host needs the files that a request names.</summary>
		protected IDesignerHostFiles? HostFiles => connection as IDesignerHostFiles;
		public string ChildLog { get { lock (childLog) return childLog.ToString(); } }
		public event EventHandler? HostExited;

		/// <summary>
		/// Raised for each line the child writes to stdout/stderr, as it arrives.
		///
		/// The accumulated <see cref="ChildLog"/> is only reachable on demand, which is no use for
		/// something the user should see while working - a child reports what it had to repair or
		/// give up on, and that context is what explains the one error the design surface shows.
		/// This project deliberately has no IDE reference, so it only surfaces the lines; where they
		/// are displayed is the IDE side's decision (see DesignerOutput).
		///
		/// Raised on the log-pump thread, so handlers must be thread-safe, and a throwing handler is
		/// swallowed rather than killing the pump.
		/// </summary>
		public event EventHandler<string>? OutputLineReceived;

		/// <summary>For subclasses that have an extra log source of their own (an Android device's
		/// logcat): surfaces <paramref name="line"/> exactly like a line the child wrote itself.</summary>
		protected void RaiseOutputLine(string line)
		{
			try { OutputLineReceived?.Invoke(this, line); } catch (Exception) { }
		}

		/// <summary>Host-chosen identity for this child process, minted before launch and
		/// confirmed by the child's handshake echo. Stable for the child's life; every
		/// document opened against this child shares it (see designer-common.md's
		/// "Identity and versioning").</summary>
		public string SessionId { get; } = Guid.NewGuid().ToString("N");

		/// <summary>Absolute path of the deployed child host dll.</summary>
		protected abstract string GetChildDllPath();

		/// <summary>
		/// Overrides the "dotnet" host executable used to launch the child. Null (the default)
		/// keeps <see cref="FindDotnetHost"/>'s behavior of reusing whatever "dotnet" this process
		/// itself resolves to - correct as long as the child adopts a runtime graph of the same
		/// architecture as this process.
		///
		/// A subclass that adopts a designed app's own runtimeconfig/deps (via
		/// <c>dotnet exec --runtimeconfig ...</c>) must override this when that app is
		/// self-contained for a DIFFERENT architecture than this process: a self-contained app
		/// carries its own native host (hostpolicy.dll/coreclr.dll) built for one specific
		/// architecture, and launching it through a "dotnet" of another architecture fails before
		/// the child can report anything useful. The out-of-process/JSON-RPC design here has no
		/// same-architecture requirement of its own - only the muxer this returns does - so
		/// resolving a matching one (see DotNetSdkService.ResolveDotnetHostForArchitecture) is
		/// enough to preview a project built for another architecture than this IDE process.
		/// </summary>
		protected virtual string? DotnetHostPath => null;

		/// <summary>
		/// Builds the <c>dotnet exec</c> command line (without the <c>dotnet</c> host itself),
		/// e.g. <c>exec --runtimeconfig &lt;project&gt;.runtimeconfig.json --depsfile
		/// &lt;project&gt;.deps.json host.dll --port N --token T</c>. Subclasses add the
		/// project dependency graph when the runtime supports it.
		/// </summary>
		protected virtual string BuildCommandLine(string childDll, int port, string token)
			=> $"exec \"{childDll}\" --port {port} --token {token}";

		/// <summary>How long to wait for the child to connect back to the loopback port after it was started. A host that
		/// boots inside a device (a cold emulator running a Mono app) needs far longer than a local process.</summary>
		protected virtual TimeSpan ConnectTimeout => TimeSpan.FromSeconds(30);

		/// <summary>Timeout for the post-connect handshake. Runtimes with a slow boot (e.g.
		/// headless Uno initialization) override this with a longer limit.</summary>
		protected virtual TimeSpan HandshakeTimeout => TimeSpan.FromSeconds(15);

		/// <summary>
		/// Post-connect handshake hook, run once the RPC channel is live. The default
		/// authenticates the child with the shared token and validates the protocol version
		/// and process id. Subclasses may override to adjust the handshake (or to wait for a
		/// readiness line when a runtime cannot reply to initialize immediately).
		/// </summary>
		protected virtual async Task OnConnectedAsync(JsonRpc rpc, string token, CancellationToken cancellationToken)
		{
			var handshake = await rpc.InvokeWithParameterObjectAsync<HostHandshake>("initialize",
				new { token, protocolVersion = DesignerProtocol.Version, sessionId = SessionId }, cancellationToken)
				.WaitAsync(HandshakeTimeout, cancellationToken).ConfigureAwait(false);
			if (handshake.ProtocolVersion != DesignerProtocol.Version || connection?.ProcessId is int processId && handshake.ProcessId != processId)
				throw new InvalidDataException("The designer host returned an incompatible handshake.");
			if (handshake.SessionId != SessionId)
				throw new InvalidDataException("The designer host did not echo the expected session id.");
			Handshake = handshake;
		}

		/// <summary>Starts the host and completes the authenticated handshake.</summary>
		protected async Task StartAsync(CancellationToken cancellationToken)
		{
			// A (re)start owns a fresh set of releasable resources: a failed earlier attempt has already released its own.
			Interlocked.Exchange(ref released, 0);
			var childDll = GetChildDllPath();
			var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
			var start = new DesignerHostStart(childDll, token, OnOutputLine) {
				ConnectTimeout = ConnectTimeout,
				Program = DotnetHostPath ?? FindDotnetHost(),
				CommandLine = port => BuildCommandLine(childDll, port, token),
				Configure = ConfigureChildProcess
			};
			ConfigureStart(start);

			using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			starting = stop;
			IDesignerHostConnection? host = null;
			JsonRpc? rpc = null;
			try {
				if (disposing)
					stop.Cancel();
				host = await Starter.StartAsync(start, stop.Token).ConfigureAwait(false);
				var handler = new HeaderDelimitedMessageHandler(host.Stream, host.Stream, DesignerJsonRpc.CreateFormatter());
				rpc = new JsonRpc(handler);
				DesignerJsonRpc.AttachDiagnosticTracing(rpc);
				rpc.StartListening();
				this.rpc = rpc;
				connection = host;
				_ = ReportExitAsync(host);
				await OnConnectedAsync(rpc, token, stop.Token).ConfigureAwait(false);
			} catch (Exception ex) {
				rpc?.Dispose();
				var childExited = ex is DesignerHostExitedException || host is { HasExited: true };
				var exitCode = (ex as DesignerHostExitedException)?.ExitCode;
				if (host != null) {
					if (childExited) {
						exitCode = await host.Exited.ConfigureAwait(false);
						ReportExit(host, exitCode);
					}
					connection = null; // from here on it is ended by this method, which is nothing to report
					host.Kill();
					host.Dispose();
				} else if (childExited) {
					ReportExit(null, exitCode);
				}
				var childLog = ChildLog;
				// A start that failed leaves nothing for Dispose to clean up (the child is gone), so
				// release what the child did not own (a device app, a temp script) here as well.
				ReleaseOnce();
				if (childExited)
					throw new InvalidOperationException(
						$"The designer host process exited before connecting (exit code {exitCode?.ToString() ?? "unknown"})." +
						(string.IsNullOrEmpty(childLog) ? "" : $" Child log:{Environment.NewLine}{childLog}"), ex);
				// A child that is still running but never connects used to surface as a bare
				// TimeoutException, with the one thing that explains it - the child's own output -
				// discarded. A packaged payload that cannot resolve an assembly, or one whose host
				// stalls, both look exactly like this from outside.
				if (ex is TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)) {
					throw new InvalidOperationException(
						(stop.IsCancellationRequested ? "The designer host was ended while it was starting." : "The designer host did not complete its handshake before the timeout.") +
						(string.IsNullOrEmpty(childLog) ? "" : $" Child log:{Environment.NewLine}{childLog}"), ex);
				}
				throw;
			} finally {
				starting = null;
			}
		}

		/// <summary>Allows a designer to supply runtime-specific settings that every starter has to pass on:
		/// the host's own arguments, its working directory and environment variables.</summary>
		protected virtual void ConfigureStart(DesignerHostStart start) { }

		/// <summary>Allows a designer to change the child process that is about to start. Not called when the host is
		/// not a child process; what the host needs in any case belongs in <see cref="ConfigureStart"/>.</summary>
		protected virtual void ConfigureChildProcess(ProcessStartInfo startInfo) { }

		void OnOutputLine(string line)
		{
			lock (childLog) childLog.AppendLine(line);
			RaiseOutputLine(line);
		}

		async Task ReportExitAsync(IDesignerHostConnection host)
		{
			var exitCode = await host.Exited.ConfigureAwait(false);
			if (connection == host)
				ReportExit(host, exitCode);
		}

		/// <param name="host">Null when the host ended before it connected.</param>
		void ReportExit(IDesignerHostConnection? host, int? exitCode)
		{
			// A host that ends during the handshake is noticed twice: by the failed call and by ReportExitAsync.
			if (disposing || host != null && Interlocked.Exchange(ref reportedHost, host) == host) return;
			// The host's own output rarely says why it died (a native crash writes nothing), so the exit
			// code goes into the child log: it is attached to every error shown for this host and is
			// what tells a crash (0xC0000005, 0xC000027B ...) from a kill (-1) when it is diagnosed.
			// It is also raised as an output line, because the designers' output channels outlive the
			// host: after a recovery the child log belongs to the replacement host, and the dead one's
			// exit code would otherwise be gone.
			var exitLine = exitCode is int code
				? $"[designer host exited, exit code {unchecked((uint)code):X8} ({code})]"
				: "[designer host exited]";
			lock (childLog) childLog.AppendLine(exitLine);
			// Raised off the calling thread on purpose: a subscriber that re-enters the shared host broker
			// (FormsDesignerHostClient.OnConnectionExited -> Invalidate) waits on a semaphore that
			// the caller may hold. That self-deadlocked the UI thread.
			Task.Run(() => {
				RaiseOutputLine(exitLine);
				HostExited?.Invoke(this, EventArgs.Empty);
			});
		}

		/// <summary>The limit for opening a document, for a host whose first document takes longer than its other operations.</summary>
		public virtual TimeSpan OpenTimeout => operationTimeout;

		/// <summary>How long a call may take in all while its host is computing: past the call's own limit a host is given up only when it
		/// did next to nothing since. Zero: the call's own limit is final.</summary>
		protected virtual TimeSpan BusyLimit => TimeSpan.Zero;

		/// <summary>Whether a host that has not answered in time was at work since: a tenth of one processor is much more than a blocked
		/// host uses, and less than one gets on a machine with a lot to do.</summary>
		bool WorkedSince(TimeSpan? before, TimeSpan interval)
			=> connection is { HasExited: false } host && host.ProcessorTime - before >= interval / 10;

		/// <summary>Invokes a JSON-RPC method on the child with the shared timeout; by default a timeout
		/// terminates the host (it can no longer be trusted to be responsive).</summary>
		/// <param name="terminateHostOnTimeout">False for a call whose timeout says nothing about the host's
		/// health - closing a session on a host that is still busy opening the next document - so that a late
		/// answer does not take the other sessions of a shared host down with it.</param>
		public virtual Task<T> InvokeAsync<T>(string method, object arguments, CancellationToken cancellationToken, TimeSpan? timeout = null, bool terminateHostOnTimeout = true)
		{
			if (!IsAlive)
				throw new IOException("The designer host is not running.");
			return InvokeCoreAsync<T>(method, arguments, cancellationToken, timeout ?? operationTimeout, terminateHostOnTimeout);
		}

		async Task<T> InvokeCoreAsync<T>(string method, object arguments, CancellationToken cancellationToken, TimeSpan timeout, bool terminateHostOnTimeout)
		{
			if (terminateHostOnTimeout && connection is { SharesProcess: true })
				timeout = Timeout.InfiniteTimeSpan;
			var watch = Stopwatch.StartNew();
			try {
				var call = rpc.InvokeWithParameterObjectAsync<T>(method, arguments, cancellationToken);
				while (true) {
					var before = connection?.ProcessorTime;
					try {
						return await call.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
					} catch (TimeoutException) when (terminateHostOnTimeout && watch.Elapsed < BusyLimit && WorkedSince(before, timeout)) {
						OnOutputLine($"[designer host still works on '{method}' after {watch.Elapsed.TotalSeconds:0} s]");
					}
				}
			} catch (TimeoutException) {
				var log = ChildLog;
				if (terminateHostOnTimeout)
					TerminateHost();
				throw new TimeoutException($"The designer host did not complete '{method}' within {(watch.Elapsed < timeout * 2 ? timeout : watch.Elapsed)}."
					+ (String.IsNullOrWhiteSpace(log) ? "" : Environment.NewLine + "Child log:" + Environment.NewLine + log));
			} catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested) {
				var log = ChildLog;
				if (!String.IsNullOrWhiteSpace(log))
					throw new OperationCanceledException($"The designer host operation '{method}' was cancelled."
						+ Environment.NewLine + "Child log:" + Environment.NewLine + log, exception, cancellationToken);
				throw;
			} catch (ConnectionLostException) {
				// The host ended while it worked on this call. StreamJsonRpc only knows that "the connection was lost".
				NoticeExit();
				var log = ChildLog;
				throw new IOException($"The designer host ended before it completed '{method}'."
					+ (String.IsNullOrWhiteSpace(log) ? "" : Environment.NewLine + "Child log:" + Environment.NewLine + log));
			} catch (ObjectDisposedException) {
				// StreamJsonRpc disposes itself as soon as the underlying pipe breaks, which can win
				// the race against this.IsAlive noticing the child has exited (e.g. a native crash
				// closes the pipe before Process.Exited fires). Left as ObjectDisposedException, this
				// surfaces to the user as "Cannot access a disposed object. Object name: 'JsonRpc'." -
				// true, but useless: it names the wrong thing. Normalize it to the same
				// "host is gone" shape as every other exit path, with the child's own log attached.
				NoticeExit();
				var log = ChildLog;
				throw new IOException($"The designer host process is no longer running ('{method}' could not be sent)."
					+ (String.IsNullOrWhiteSpace(log) ? "" : Environment.NewLine + "Child log:" + Environment.NewLine + log));
			}
		}

		/// <summary>The channel can close a moment before the end of the host is announced; asking the system announces it.</summary>
		protected void NoticeExit() => _ = connection?.HasExited;

		/// <summary>Kills the child process tree.</summary>
		public void TerminateHost()
		{
			CancelStart();
			connection?.Kill();
			// Killing the child does not take down what it left on a device (an app, a port bridge);
			// a terminated host is dead for good, so release now rather than waiting for a Dispose
			// some callers never make.
			ReleaseOnce();
		}

		/// <summary>Ends a start that is still waiting for its host; the starter ends the host.</summary>
		void CancelStart()
		{
			try {
				starting?.Cancel();
			} catch (ObjectDisposedException) {
				// The start finished in between.
			}
		}

		static string FindDotnetHost()
		{
			var current = Environment.ProcessPath; // null where there are no processes
			if (!String.IsNullOrEmpty(current) && Path.GetFileName(current).StartsWith("dotnet", StringComparison.OrdinalIgnoreCase))
				return current;
			var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
			return !String.IsNullOrEmpty(root) ? Path.Combine(root, "dotnet") : "dotnet";
		}

		/// <summary>Ends the host and returns when it is gone, which can take seconds when it hangs. On a UI thread use
		/// <see cref="DisposeAsync"/>.</summary>
		public void Dispose()
		{
			if (disposing) return;
			disposing = true;
			CancelStart();
			var host = connection;
			try {
				if (host is { HasExited: false })
					rpc.InvokeAsync("shutdown").Wait(TimeSpan.FromSeconds(3));
			} catch { }
			try { rpc?.Dispose(); } catch { }
			// Closes the channel, waits a moment for the host to end by itself, and ends it otherwise.
			try { host?.Dispose(); } catch { }
			ReleaseOnce();
		}

		/// <summary>Ends the host like <see cref="Dispose"/>, without keeping the caller's thread. The client counts as ended
		/// at once; the task completes when the host is gone. When the application ends before that, the rest is done then.</summary>
		public async ValueTask DisposeAsync()
		{
			if (disposing) return;
			disposing = true;
			CancelStart();
			ClientsBeingEnded.Add(this);
			try {
				var host = connection;
				try {
					if (host is { HasExited: false })
						await rpc.InvokeAsync("shutdown").WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
				} catch { }
				try { rpc?.Dispose(); } catch { }
				// The host's Dispose waits for its end.
				try { if (host != null) await Task.Run(host.Dispose).ConfigureAwait(false); } catch { }
				ReleaseOnce();
			} finally {
				ClientsBeingEnded.Remove(this);
			}
		}

		/// <summary>The clients whose <see cref="DisposeAsync"/> is under way. What they own outside their host (an app on a
		/// device) must not stay behind when the application ends first.</summary>
		static class ClientsBeingEnded
		{
			static readonly HashSet<DesignerHostProcessClient> clients = new HashSet<DesignerHostProcessClient>();

			static ClientsBeingEnded() => AppDomain.CurrentDomain.ProcessExit += (_, _) => ReleaseAll();

			public static void Add(DesignerHostProcessClient client) { lock (clients) clients.Add(client); }
			public static void Remove(DesignerHostProcessClient client) { lock (clients) clients.Remove(client); }

			public static void ReleaseAll()
			{
				DesignerHostProcessClient[] remaining;
				lock (clients) remaining = clients.ToArray();
				// They have been asked to end; a moment for those that do.
				var hosts = remaining.Select(client => client.connection).OfType<IDesignerHostConnection>().ToArray();
				Task.WaitAll(hosts.Select(host => host.Exited).ToArray<Task>(), TimeSpan.FromSeconds(1));
				foreach (var host in hosts) host.Kill();
				foreach (var client in remaining) client.ReleaseOnce();
			}
		}

		/// <summary>What the end of the application does with the clients that are still being ended.</summary>
		internal static void EndRemaining() => ClientsBeingEnded.ReleaseAll();

		int released;

		/// <summary>Runs <see cref="OnDisposed"/> at most once per client, whether the start failed or
		/// the client was disposed (or both).</summary>
		void ReleaseOnce()
		{
			if (Interlocked.Exchange(ref released, 1) == 0) {
				try { OnDisposed(); } catch { }
			}
		}

		/// <summary>Called once at the end of <see cref="Dispose"/>, after the graceful shutdown
		/// and the child's exit, so a subclass can release what the child process does not own
		/// (an app left running on a device, an extra log process). Must not throw.</summary>
		protected virtual void OnDisposed() { }
	}
}
