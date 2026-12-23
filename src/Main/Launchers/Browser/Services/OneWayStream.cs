namespace OpenDevelop.Launchers.Browser;

/// <summary>A stream that only reads or only writes, without a position.</summary>
abstract class OneWayStream(bool writes) : Stream
{
	public override bool CanRead => !writes;
	public override bool CanWrite => writes;
	public override bool CanSeek => false;
	public override long Length => throw new NotSupportedException();
	public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Flush() { }
	public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		Write(buffer.Span);
		return default;
	}

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		Write(buffer.AsSpan(offset, count));
		return Task.CompletedTask;
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new NotSupportedException();

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

	/// <summary>The page goes on meanwhile.</summary>
	public override int Read(byte[] buffer, int offset, int count)
	{
		Task<int> read = ReadAsync(buffer, offset, count, default);
		PageWait.Until(read);
		return read.GetAwaiter().GetResult();
	}
}
