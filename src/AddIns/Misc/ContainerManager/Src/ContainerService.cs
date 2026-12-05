using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// UI-neutral facade the pad and the DevFlow actions share: one snapshot of status, containers and images,
	/// and one change event, so both surfaces always show the same state.
	/// </summary>
	public sealed class ContainerService
	{
		public static ContainerService Default { get; } = new ContainerService(ContainerRuntimeFactory.CreateDefault());

		readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

		public ContainerService(IContainerRuntime runtime) => Runtime = runtime;

		public IContainerRuntime Runtime { get; }
		public RuntimeStatus Status { get; private set; } = new RuntimeStatus(false, false, null, "Not loaded yet.");
		public IReadOnlyList<ContainerInfo> Containers { get; private set; } = Array.Empty<ContainerInfo>();
		public IReadOnlyList<ImageInfo> Images { get; private set; } = Array.Empty<ImageInfo>();
		public string? LastError { get; private set; }

		/// <summary>Raised after every refresh or operation, on whichever thread finished it.</summary>
		public event EventHandler? Changed;

		public async Task RefreshAsync(CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				await RefreshCoreAsync(ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>Runs one operation, records its failure in <see cref="LastError"/>, then refreshes. Returns success.</summary>
		public async Task<bool> ExecuteAsync(Func<IContainerRuntime, Task> operation, CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			var ok = true;
			try {
				try {
					await operation(Runtime).ConfigureAwait(false);
					LastError = null;
				} catch (ContainerOperationException ex) {
					LastError = ex.Message;
					ok = false;
				}
				await RefreshCoreAsync(ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
			return ok;
		}

		async Task RefreshCoreAsync(CancellationToken ct)
		{
			try {
				Status = await Runtime.GetStatusAsync(ct).ConfigureAwait(false);
				if (Status.Available && Status.ServiceRunning) {
					Containers = await Runtime.ListContainersAsync(ct).ConfigureAwait(false);
					Images = await Runtime.ListImagesAsync(ct).ConfigureAwait(false);
				} else {
					Containers = Array.Empty<ContainerInfo>();
					Images = Array.Empty<ImageInfo>();
				}
			} catch (ContainerOperationException ex) {
				LastError = ex.Message;
			}
		}
	}
}
