using System;
using System.IO;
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
	/// is written. Disposing the channel stops further writes; the category and its text stay in the pad.
	/// </summary>
	public sealed class OutputChannel : IDisposable
	{
		readonly ChannelWriter writer;

		internal OutputChannel(string displayName, IOutputChannelSink sink)
		{
			DisplayName = displayName;
			writer = new ChannelWriter(sink);
		}

		public string DisplayName { get; }

		/// <summary>Writes to the channel.</summary>
		public TextWriter Writer => writer;

		public void Dispose() => writer.Dispose();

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
