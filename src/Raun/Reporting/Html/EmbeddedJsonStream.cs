namespace Raun.Reporting.Html;

/// <summary>
/// Writes UTF-8 JSON into a script element: every <c>&lt;</c> becomes the JSON escape <c>\u003C</c>, so no
/// text in the model can close the element or open another. In valid JSON the character occurs only
/// inside strings, and in UTF-8 its byte is never part of another character. The rest stays readable.
/// </summary>
internal sealed class EmbeddedJsonStream(Stream destination) : Stream
{
    private static readonly byte[] Escape = "\\u003C"u8.ToArray();

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        for (int next; (next = buffer.IndexOf((byte)'<')) >= 0; buffer = buffer[(next + 1)..])
        {
            destination.Write(buffer[..next]);
            destination.Write(Escape);
        }
        destination.Write(buffer);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        for (int next; (next = buffer.Span.IndexOf((byte)'<')) >= 0; buffer = buffer[(next + 1)..])
        {
            await destination.WriteAsync(buffer[..next], cancellationToken).ConfigureAwait(false);
            await destination.WriteAsync(Escape, cancellationToken).ConfigureAwait(false);
        }
        await destination.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override void Flush() => destination.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => destination.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
