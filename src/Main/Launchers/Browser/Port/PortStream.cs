using System.Buffers;
using System.IO.Pipelines;

namespace OpenDevelop.Launchers.Browser;

/// <summary>The messages between the page and a web worker as a stream: what is written goes out as one message per flush.</summary>
public sealed class PortStream(Action<byte[]> post) : Stream
{
	// Without a limit: the one thread that writes is also the one that has to read.
	readonly Pipe incoming = new(new PipeOptions(pauseWriterThreshold: 0));
	readonly MemoryStream outgoing = new();

	/// <summary>Takes a message of the other side.</summary>
	public void Receive(byte[] message)
	{
		incoming.Writer.Write(message);
		_ = incoming.Writer.FlushAsync();
	}

	/// <summary>The other side is gone: the reader comes to the end.</summary>
	public void End() => incoming.Writer.Complete();

	public override void Flush()
	{
		byte[] message;
		lock (outgoing) {
			if (outgoing.Length == 0)
				return;
			message = outgoing.ToArray();
			outgoing.SetLength(0);
		}
		post(message);
	}

	public override Task FlushAsync(CancellationToken cancellationToken)
	{
		Flush();
		return Task.CompletedTask;
	}

	public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

	public override void Write(ReadOnlySpan<byte> buffer)
	{
		lock (outgoing)
			outgoing.Write(buffer);
	}

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		Write(buffer.AsSpan(offset, count));
		return Task.CompletedTask;
	}

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		Write(buffer.Span);
		return default;
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		ReadResult result = await incoming.Reader.ReadAsync(cancellationToken);
		int count = (int)Math.Min(result.Buffer.Length, buffer.Length);
		ReadOnlySequence<byte> part = result.Buffer.Slice(0, count);
		part.CopyTo(buffer.Span);
		incoming.Reader.AdvanceTo(part.End); // The pipe takes the memory of the part back.
		return count;
	}

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

	public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The one thread cannot wait: read asynchronously.");

	public override bool CanRead => true;
	public override bool CanWrite => true;
	public override bool CanSeek => false;
	public override long Length => throw new NotSupportedException();
	public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
}
