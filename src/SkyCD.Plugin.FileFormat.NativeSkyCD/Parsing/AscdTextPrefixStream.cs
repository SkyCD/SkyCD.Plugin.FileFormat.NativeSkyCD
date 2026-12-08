using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Parsing;

/// <summary>Replays the bytes read while determining the encoding of a nonseekable ASCD stream.</summary>
internal sealed class AscdTextPrefixStream(Stream source, ReadOnlyMemory<byte> prefix) : Stream
{
    public override bool CanRead => source.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) =>
        prefix.IsEmpty ? source.Read(buffer) : CopyPrefix(buffer);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return prefix.IsEmpty
            ? source.ReadAsync(buffer, cancellationToken)
            : ValueTask.FromResult(CopyPrefix(buffer.Span));
    }

    private int CopyPrefix(Span<byte> buffer)
    {
        var count = Math.Min(prefix.Length, buffer.Length);
        prefix.Span[..count].CopyTo(buffer);
        prefix = prefix[count..];
        return count;
    }

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
