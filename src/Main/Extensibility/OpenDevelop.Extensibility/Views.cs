using System;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Views
{
	/// <summary>The views area: tool windows the IDE owns, such as the Output pad.</summary>
	public sealed class ViewsExtensibility
	{
		internal ViewsExtensibility(OpenDevelopExtensibility extensibility)
		{
			Output = new OutputExtensibility(extensibility);
		}

		/// <summary>The Output pad.</summary>
		public OutputExtensibility Output { get; }
	}

	/// <summary>Creates channels (categories) of the Output pad.</summary>
	public sealed class OutputExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal OutputExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// Creates an Output pad category named <paramref name="displayName"/>, or reuses the one that already has that
		/// name, and returns a channel that writes to it.
		/// </summary>
		public async Task<OutputChannel> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A display name is required.", nameof(displayName));
			cancellationToken.ThrowIfCancellationRequested();
			IOutputChannelSink sink = await extensibility.Host.CreateOutputChannelAsync(displayName, cancellationToken).ConfigureAwait(false);
			return new OutputChannel(displayName, sink);
		}
	}

	/// <summary>
	/// A channel of the Output pad. <see cref="Writer"/> may be used from any thread; text appears in the order it
	/// is written. <see cref="PipeWriter"/> takes UTF-8 bytes instead; do not mix it with the text writes, whose
	/// order relative to the bytes is not defined. Disposing the channel delivers what the pipe still holds and stops
	/// further writes; the category and its text stay in the pad.
	/// </summary>
	public sealed class OutputChannel : IDisposable
	{
		readonly ChannelWriter writer;
		readonly object pipeGate = new();
		Pipe? pipe;
		Task? pump;
		bool disposed;

		internal OutputChannel(string displayName, IOutputChannelSink sink)
		{
			DisplayName = displayName;
			writer = new ChannelWriter(sink);
		}

		public string DisplayName { get; }

		/// <summary>Writes to the channel.</summary>
		public TextWriter Writer => writer;

		/// <summary>Writes <paramref name="value"/> and a line break to the channel.</summary>
		public Task WriteLineAsync(string? value)
		{
			writer.WriteLine(value);
			return Task.CompletedTask;
		}

		/// <summary>Writes UTF-8 encoded bytes to the channel; text appears once the bytes are flushed.</summary>
		public PipeWriter PipeWriter {
			get {
				lock (pipeGate) {
					if (disposed)
						throw new ObjectDisposedException(nameof(OutputChannel));
					if (pipe == null) {
						// The reader runs inside the writer's flush, so what was flushed has reached the pad when the
						// flush returns, and closing the channel does not have to wait for another thread.
						pipe = new Pipe(new PipeOptions(readerScheduler: PipeScheduler.Inline, useSynchronizationContext: false));
						pump = PumpAsync(pipe.Reader);
					}
					return pipe.Writer;
				}
			}
		}

		async Task PumpAsync(PipeReader reader)
		{
			Decoder decoder = new UTF8Encoding(false).GetDecoder();
			try {
				while (true) {
					ReadResult result = await reader.ReadAsync().ConfigureAwait(false);
					foreach (ReadOnlyMemory<byte> segment in result.Buffer) {
						var chars = new char[decoder.GetCharCount(segment.Span, flush: false)];
						int count = decoder.GetChars(segment.Span, chars, flush: false);
						writer.WriteRaw(new string(chars, 0, count));
					}
					reader.AdvanceTo(result.Buffer.End);
					if (result.IsCompleted || result.IsCanceled)
						break;
				}
				// An incomplete sequence at the end becomes a replacement character.
				var tail = new char[decoder.GetCharCount(ReadOnlySpan<byte>.Empty, flush: true)];
				writer.WriteRaw(new string(tail, 0, decoder.GetChars(ReadOnlySpan<byte>.Empty, tail, flush: true)));
				await reader.CompleteAsync().ConfigureAwait(false);
			} catch (Exception ex) {
				await reader.CompleteAsync(ex).ConfigureAwait(false);
			}
		}

		public void Dispose()
		{
			Task? running;
			Pipe? closing;
			lock (pipeGate) {
				if (disposed)
					return;
				disposed = true;
				running = pump;
				closing = pipe;
			}
			// Bytes already written reach the pad before the text writer closes. There is something to wait for only
			// while another thread is inside a flush.
			closing?.Writer.Complete();
			running?.GetAwaiter().GetResult();
			writer.Dispose();
		}

		sealed class ChannelWriter : TextWriter
		{
			readonly IOutputChannelSink sink;
			readonly object gate = new();
			bool disposed;

			public ChannelWriter(IOutputChannelSink sink)
			{
				this.sink = sink;
				NewLine = "\n";
			}

			public override Encoding Encoding => Encoding.Unicode;

			/// <summary>The pipe's decoded text: written unless the channel is closed, never throwing.</summary>
			internal void WriteRaw(string value)
			{
				if (value.Length == 0)
					return;
				lock (gate) {
					if (!disposed)
						sink.Write(value);
				}
			}

			public override void Write(char value) => Write(value.ToString());

			public override void Write(string? value)
			{
				if (string.IsNullOrEmpty(value))
					return;
				lock (gate) {
					if (disposed)
						throw new ObjectDisposedException(nameof(OutputChannel));
					sink.Write(value);
				}
			}

			public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

			public override void WriteLine(string? value) => Write((value ?? "") + NewLine);

			public override Task WriteAsync(string? value)
			{
				Write(value);
				return Task.CompletedTask;
			}

			public override Task WriteLineAsync(string? value)
			{
				WriteLine(value);
				return Task.CompletedTask;
			}

			protected override void Dispose(bool disposing)
			{
				lock (gate)
					disposed = true;
				base.Dispose(disposing);
			}
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Views;

	public static class ViewsExtensibilityExtensions
	{
		/// <summary>The views area of the IDE API.</summary>
		public static ViewsExtensibility Views(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new ViewsExtensibility(extensibility);
		}
	}
}
