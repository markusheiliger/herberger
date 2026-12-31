namespace Herberger.Platform.Storage;

/// <summary>Exposes the length and position required by the SDK's multipart wrapper without spooling the request body.</summary>
internal sealed class SinglePassUploadStream(Stream source, long length) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set
        {
            if (value != _position)
            {
                throw new NotSupportedException("A streamed upload part cannot be replayed. Resend the part.");
            }
        }
    }

    private long _position;

    public override int Read(byte[] buffer, int offset, int count) =>
        Advance(source.Read(buffer, offset, (int)Math.Min(count, length - _position)));

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        await ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var available = (int)Math.Min(buffer.Length, length - _position);
        return Advance(await source.ReadAsync(buffer[..available], cancellationToken).ConfigureAwait(false));
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return _position;
    }

    public override void Flush() => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Advance(int count)
    {
        _position += count;
        return count;
    }
}
