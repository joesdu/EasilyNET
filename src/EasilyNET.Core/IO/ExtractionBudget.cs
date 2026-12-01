using System.Buffers;

namespace EasilyNET.Core.IO;

/// <summary>
/// 解压字节预算: 在拷贝过程中累计已写出的字节数,超过上限立即抛出 <see cref="InvalidDataException" />。
/// 用于防御压缩炸弹(少量压缩数据展开为巨量数据)。线程安全,可被多个并行解压任务共享。
/// </summary>
internal sealed class ExtractionBudget(long maxBytes)
{
    private const int BufferSize = 81920;
    private readonly long _maxBytes = maxBytes;
    private long _remaining = maxBytes;

    internal static void EnsureEntryCount(int count, int maxEntries)
    {
        if (count > maxEntries)
        {
            throw new InvalidDataException($"Archive contains {count} entries, exceeding the limit of {maxEntries}.");
        }
    }

    private void Consume(int count)
    {
        if (Interlocked.Add(ref _remaining, -count) < 0)
        {
            throw new InvalidDataException($"Decompressed data exceeds the limit of {_maxBytes} bytes.");
        }
    }

    internal void Copy(Stream source, Stream destination)
    {
        if (_maxBytes == long.MaxValue)
        {
            source.CopyTo(destination);
            return;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                Consume(read);
                destination.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal async Task CopyAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        if (_maxBytes == long.MaxValue)
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                Consume(read);
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
