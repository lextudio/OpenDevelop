using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// How the debugger reaches a visualizer's object source for one visualized value: it runs the extension's
	/// VisualizerObjectSource in the program being debugged.
	/// </summary>
	public interface IVisualizerObjectSourceChannel
	{
		/// <summary>The object source's GetData output when <paramref name="message"/> is null, otherwise its TransferData answer.</summary>
		Task<byte[]> TransferAsync(byte[] message, CancellationToken cancellationToken);

		/// <summary>Replaces the value with the object the object source's CreateReplacementObject makes from <paramref name="message"/>.</summary>
		Task ReplaceAsync(byte[] message, CancellationToken cancellationToken);
	}

	/// <summary>
	/// The object source channels of the open visualizer windows, by the id an extension's VisualizerObjectSourceClient
	/// sends back through the host.
	/// </summary>
	public static class VisualizerObjectSources
	{
		static readonly ConcurrentDictionary<int, IVisualizerObjectSourceChannel> channels = new();
		static int nextId;

		/// <summary>Registers <paramref name="channel"/> and returns its id (never 0, which means "none").</summary>
		public static int Register(IVisualizerObjectSourceChannel channel)
		{
			if (channel == null)
				throw new ArgumentNullException(nameof(channel));
			int id;
			do {
				id = Interlocked.Increment(ref nextId);
			} while (id == 0 || !channels.TryAdd(id, channel));
			return id;
		}

		public static void Unregister(int id) => channels.TryRemove(id, out _);

		/// <summary>The channel registered under <paramref name="id"/>; throws when its visualizer window has closed.</summary>
		public static IVisualizerObjectSourceChannel Get(int id)
			=> channels.TryGetValue(id, out IVisualizerObjectSourceChannel channel) ? channel
				: throw new InvalidOperationException("The visualized value is no longer available.");
	}
}
