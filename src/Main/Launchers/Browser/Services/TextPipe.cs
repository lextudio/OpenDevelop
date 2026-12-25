using System.Buffers;
using System.IO.Pipelines;
using System.Text;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Text that arrives in pieces, as a stream of UTF-8.</summary>
sealed class TextPipe() : OneWayStream(writes: false)
{
	// Without a limit: the one thread that writes is also the one that has to read.
	readonly Pipe pipe = new(new PipeOptions(pauseWriterThreshold: 0));
	readonly TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
	bool ended;

	/// <summary>Completes when the reader has come to the end.</summary>
	public Task IsRead => read.Task;

	public void Write(string text)
	{
		if (ended)
			return;
		pipe.Writer.Write(Encoding.UTF8.GetBytes(text));
		_ = pipe.Writer.FlushAsync();
	}

	public void End()
	{
		if (!ended)
			pipe.Writer.Complete();
		ended = true;
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		ReadResult result = await pipe.Reader.ReadAsync(cancellationToken);
		int count = (int)Math.Min(result.Buffer.Length, buffer.Length);
		ReadOnlySequence<byte> part = result.Buffer.Slice(0, count);
		part.CopyTo(buffer.Span);
		pipe.Reader.AdvanceTo(part.End); // The pipe takes the memory of the part back.
		if (count == 0 && result.IsCompleted)
			read.TrySetResult();
		return count;
	}
}
