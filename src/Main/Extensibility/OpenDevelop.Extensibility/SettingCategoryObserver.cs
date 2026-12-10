using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// Keeps a snapshot of a category's settings up to date (VS's SettingCategoryObserver&lt;T&gt;). VS generates the
	/// subclass; in OpenDevelop the extension writes it, naming the settings it observes and building the snapshot in
	/// <see cref="HandleUpdate"/>. The first snapshot is built from the values read when the observer starts, then again
	/// after every change of one of the settings, in order and on the thread pool, until the observer is disposed.
	/// </summary>
	public abstract class SettingCategoryObserver<T> : IDisposable
	{
		readonly Hosting.IExtensibilityHost host;
		readonly Setting[] settings;
		readonly Pump pump;
		readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly object gate = new();
		T snapshot;

		/// <param name="categoryId">The observed category's full id.</param>
		/// <param name="settings">The settings the snapshot is built from (VS's generator finds them in the category).</param>
		/// <param name="initialSnapshot">The snapshot <see cref="HandleUpdate"/> first updates.</param>
		protected SettingCategoryObserver(OpenDevelopExtensibility extensibility, string categoryId, IReadOnlyCollection<Setting> settings, T initialSnapshot)
		{
			ArgumentNullException.ThrowIfNull(extensibility);
			CategoryId = categoryId ?? throw new ArgumentNullException(nameof(categoryId));
			ArgumentNullException.ThrowIfNull(settings);
			this.settings = settings.ToArray();
			if (this.settings.Any(s => s == null))
				throw new ArgumentException("A setting cannot be null.", nameof(settings));
			host = extensibility.Host;
			snapshot = initialSnapshot;
			pump = new Pump(this);
			// Started on the thread pool, so HandleUpdate never runs before the subclass's constructor has finished.
			_ = Task.Run(StartAsync);
		}

		/// <summary>The observed category's full id.</summary>
		public string CategoryId { get; }

		/// <summary>Raised with the new snapshot after one of the settings changes.</summary>
		public event Func<T, Task>? Changed;

		/// <summary>The current snapshot, once the first one has been built.</summary>
		public async Task<T> GetSnapshotAsync(CancellationToken cancellationToken)
		{
			await ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
			lock (gate)
				return snapshot;
		}

		/// <summary>
		/// Builds the next snapshot from the previous one and the settings' effective values (VS's SettingValues), keyed by
		/// setting id.
		/// </summary>
		protected abstract T HandleUpdate(T snapshot, IReadOnlyDictionary<string, object?> values);

		public void Dispose()
		{
			pump.Dispose();
			ready.TrySetCanceled();
		}

		async Task StartAsync()
		{
			try {
				pump.Attach(await host.SubscribeSettingChangesAsync(pump.Post, CancellationToken.None).ConfigureAwait(false));
				pump.Start();
			} catch (Exception ex) {
				ready.TrySetException(ex);
			}
		}

		async Task UpdateAsync(bool first, CancellationToken cancellationToken)
		{
			T next;
			try {
				var values = new Dictionary<string, object?>(StringComparer.Ordinal);
				foreach (Setting setting in settings)
					values[setting.Id] = setting.ParseValue(await host.ReadSettingAsync(setting.Id, cancellationToken).ConfigureAwait(false),
						await setting.UsesAlternateDefaultAsync(host, cancellationToken).ConfigureAwait(false));
				cancellationToken.ThrowIfCancellationRequested();
				T previous;
				lock (gate)
					previous = snapshot;
				next = HandleUpdate(previous, values);
				lock (gate)
					snapshot = next;
			} catch (Exception ex) when (first) {
				ready.TrySetException(ex);
				throw;
			}
			if (first) {
				ready.TrySetResult();
				return;
			}
			if (Changed is { } changed) {
				foreach (Func<T, Task> handler in changed.GetInvocationList().Cast<Func<T, Task>>())
					await handler(next).ConfigureAwait(false);
			}
		}

		// Delivers the first read and then each change of an observed setting, one at a time.
		sealed class Pump : OrderedEventSubscription<string?>
		{
			readonly SettingCategoryObserver<T> owner;

			internal Pump(SettingCategoryObserver<T> owner)
				: base(owner.host)
			{
				this.owner = owner;
			}

			internal void Start() => Enqueue(null);

			internal void Post(string id)
			{
				if (owner.settings.Any(setting => setting.DependsOn(id)))
					Enqueue(id);
			}

			protected override Task DeliverAsync(string? id, CancellationToken cancellationToken) => owner.UpdateAsync(id == null, cancellationToken);
		}
	}
}
