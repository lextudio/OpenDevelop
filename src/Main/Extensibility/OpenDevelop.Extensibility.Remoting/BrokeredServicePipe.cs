using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// One client's connection to a service shared between processes (<see cref="BrokeredServiceConfiguration"/>): a named
	/// pipe of the current user only, under a name the IDE passes from the offering process to the client, so calls go
	/// straight from one process to the other.
	/// </summary>
	public static class BrokeredServicePipe
	{
		/// <summary>How long the offering side waits for the client, and the client for the pipe.</summary>
		public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

		/// <summary>Serves <paramref name="service"/> to the one client that connects to the returned pipe name, then disposes it.</summary>
		public static string Serve(Type contract, object service)
		{
			ArgumentNullException.ThrowIfNull(contract);
			ArgumentNullException.ThrowIfNull(service);
			string name = "od-svc-" + Guid.NewGuid().ToString("N");
			var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			_ = ServeAsync(pipe, contract, service);
			return name;
		}

		static async Task ServeAsync(NamedPipeServerStream pipe, Type contract, object service)
		{
			try {
				await using (pipe.ConfigureAwait(false)) {
					using (var timeout = new CancellationTokenSource(ConnectTimeout))
						await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
					using var rpc = new JsonRpc(pipe);
					rpc.AddLocalRpcTarget(contract, service, null);
					rpc.StartListening();
					await rpc.Completion.ConfigureAwait(false);
				}
			} catch (Exception ex) when (ex is OperationCanceledException or IOException or ConnectionLostException or ObjectDisposedException) {
				// The client never came, or its process ended.
			} finally {
				try {
					if (service is IAsyncDisposable asyncDisposable)
						await asyncDisposable.DisposeAsync().ConfigureAwait(false);
					else
						(service as IDisposable)?.Dispose();
				} catch (Exception ex) {
					Console.Error.WriteLine(service.GetType().FullName + ".Dispose failed: " + ex);
				}
			}
		}

		/// <summary>A proxy implementing <paramref name="contract"/> over the pipe <paramref name="name"/>; disposing it ends the connection.</summary>
		public static async Task<object> ConnectAsync(Type contract, string name, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(contract);
			ArgumentException.ThrowIfNullOrEmpty(name);
			var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			try {
				await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
				var rpc = new JsonRpc(pipe);
				object proxy = rpc.Attach(contract, null);
				rpc.StartListening();
				return proxy;
			} catch {
				await pipe.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}
	}
}
