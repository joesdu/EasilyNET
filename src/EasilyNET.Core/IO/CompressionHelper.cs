using System.IO.Compression;
using EasilyNET.Core.Essentials;

// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable UnusedType.Global
// ReSharper disable UnusedMember.Global

namespace EasilyNET.Core.IO;

/// <summary>
///     <para xml:lang="en">Compress/Decompress byte arrays</para>
///     <para xml:lang="zh">压缩/解压 字节数组</para>
/// </summary>
public static class CompressionHelper
{
    /// <summary>
    ///     <para xml:lang="en">Compress</para>
    ///     <para xml:lang="zh">压缩</para>
    /// </summary>
    /// <param name="data">
    ///     <para xml:lang="en">Byte array to compress</para>
    ///     <para xml:lang="zh">要压缩的字节数组</para>
    /// </param>
    public static byte[] Compress(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        // 无需线程安全: 方法内局部变量，生命周期完全封闭
        using var memoryStream = new PooledMemoryStream();
        using (var deflateStream = new DeflateStream(memoryStream, CompressionMode.Compress, true))
        {
            deflateStream.Write(data, 0, data.Length);
        }
        return memoryStream.ToArray();
    }

    /// <summary>
    ///     <para xml:lang="en">Compress with specified compression level</para>
    ///     <para xml:lang="zh">使用指定压缩级别进行压缩</para>
    /// </summary>
    public static byte[] Compress(byte[] data, CompressionLevel compressionLevel)
    {
        ArgumentNullException.ThrowIfNull(data);
        // 无需线程安全: 方法内局部变量，生命周期完全封闭
        using var memoryStream = new PooledMemoryStream();
        using (var deflateStream = new DeflateStream(memoryStream, compressionLevel, true))
        {
            deflateStream.Write(data, 0, data.Length);
        }
        return memoryStream.ToArray();
    }

    /// <summary>
    ///     <para xml:lang="en">Decompress</para>
    ///     <para xml:lang="zh">解压</para>
    /// </summary>
    /// <param name="compressedData">
    ///     <para xml:lang="en">Compressed byte array</para>
    ///     <para xml:lang="zh">压缩的字节数组</para>
    /// </param>
    /// <remarks>
    ///     <para xml:lang="en">No size limit is applied. For data from untrusted sources use the overload with <c>maxDecompressedBytes</c>.</para>
    ///     <para xml:lang="zh">不限制解压大小。对来源不可信的数据请使用带 <c>maxDecompressedBytes</c> 的重载(防止压缩炸弹)。</para>
    /// </remarks>
    public static byte[] Decompress(byte[] compressedData) => Decompress(compressedData, long.MaxValue);

    /// <summary>
    ///     <para xml:lang="en">Decompress with a limit on the decompressed size (zip-bomb protection)</para>
    ///     <para xml:lang="zh">限制解压后大小地解压(防压缩炸弹)</para>
    /// </summary>
    /// <param name="compressedData">
    ///     <para xml:lang="en">Compressed byte array</para>
    ///     <para xml:lang="zh">压缩的字节数组</para>
    /// </param>
    /// <param name="maxDecompressedBytes">
    ///     <para xml:lang="en">Maximum decompressed size in bytes; exceeding it throws <see cref="InvalidDataException" /></para>
    ///     <para xml:lang="zh">解压后的最大字节数,超过时抛出 <see cref="InvalidDataException" /></para>
    /// </param>
    public static byte[] Decompress(byte[] compressedData, long maxDecompressedBytes)
    {
        ArgumentNullException.ThrowIfNull(compressedData);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecompressedBytes);
        // 无需线程安全: 方法内局部变量，生命周期完全封闭
        using var memoryStream = new PooledMemoryStream(compressedData);
        using var deflateStream = new DeflateStream(memoryStream, CompressionMode.Decompress);
        using var decompressedMemoryStream = new PooledMemoryStream();
        new ExtractionBudget(maxDecompressedBytes).Copy(deflateStream, decompressedMemoryStream);
        return decompressedMemoryStream.ToArray();
    }

    /// <summary>
    ///     <para xml:lang="en">Compress asynchronously</para>
    ///     <para xml:lang="zh">异步压缩</para>
    /// </summary>
    public static async Task<byte[]> CompressAsync(byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        // 无需线程安全: 异步方法内局部变量，生命周期完全封闭
        await using var memoryStream = new PooledMemoryStream();
        await using (var deflateStream = new DeflateStream(memoryStream, CompressionMode.Compress, true))
        {
            await deflateStream.WriteAsync(data.AsMemory(), cancellationToken);
        }
        return memoryStream.ToArray();
    }

    /// <summary>
    ///     <para xml:lang="en">Compress asynchronously with specified compression level</para>
    ///     <para xml:lang="zh">使用指定压缩级别进行异步压缩</para>
    /// </summary>
    public static async Task<byte[]> CompressAsync(byte[] data, CompressionLevel compressionLevel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        // 无需线程安全: 异步方法内局部变量，生命周期完全封闭
        await using var memoryStream = new PooledMemoryStream();
        await using (var deflateStream = new DeflateStream(memoryStream, compressionLevel, true))
        {
            await deflateStream.WriteAsync(data.AsMemory(), cancellationToken);
        }
        return memoryStream.ToArray();
    }

    /// <summary>
    ///     <para xml:lang="en">Decompress asynchronously</para>
    ///     <para xml:lang="zh">异步解压</para>
    /// </summary>
    public static Task<byte[]> DecompressAsync(byte[] compressedData, CancellationToken cancellationToken = default) => DecompressAsync(compressedData, long.MaxValue, cancellationToken);

    /// <summary>
    ///     <para xml:lang="en">Decompress asynchronously with a limit on the decompressed size (zip-bomb protection)</para>
    ///     <para xml:lang="zh">限制解压后大小地异步解压(防压缩炸弹)</para>
    /// </summary>
    /// <param name="compressedData">
    ///     <para xml:lang="en">Compressed byte array</para>
    ///     <para xml:lang="zh">压缩的字节数组</para>
    /// </param>
    /// <param name="maxDecompressedBytes">
    ///     <para xml:lang="en">Maximum decompressed size in bytes; exceeding it throws <see cref="InvalidDataException" /></para>
    ///     <para xml:lang="zh">解压后的最大字节数,超过时抛出 <see cref="InvalidDataException" /></para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">Cancellation token</para>
    ///     <para xml:lang="zh">取消令牌</para>
    /// </param>
    public static async Task<byte[]> DecompressAsync(byte[] compressedData, long maxDecompressedBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compressedData);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecompressedBytes);
        // 无需线程安全: 异步方法内局部变量，生命周期完全封闭
        await using var input = new PooledMemoryStream(compressedData);
        await using var deflateStream = new DeflateStream(input, CompressionMode.Decompress);
        await using var output = new PooledMemoryStream();
        await new ExtractionBudget(maxDecompressedBytes).CopyAsync(deflateStream, output, cancellationToken).ConfigureAwait(false);
        // ToArray 为单次块拷贝;集合展开 [.. output] 会经由 IEnumerable<byte> 逐字节复制
        return output.ToArray();
    }

    /// <summary>
    ///     <para xml:lang="en">Compress from source stream to destination stream (async)</para>
    ///     <para xml:lang="zh">从源流压缩到目标流(异步)</para>
    /// </summary>
    public static async ValueTask CompressAsync(Stream source, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        await using var deflateStream = new DeflateStream(destination, CompressionMode.Compress, true);
        await source.CopyToAsync(deflateStream, cancellationToken);
        await deflateStream.FlushAsync(cancellationToken);
    }

    /// <summary>
    ///     <para xml:lang="en">Compress from source stream to destination stream (async, with level)</para>
    ///     <para xml:lang="zh">从源流压缩到目标流(异步, 指定级别)</para>
    /// </summary>
    public static async ValueTask CompressAsync(Stream source, Stream destination, CompressionLevel compressionLevel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        await using var deflateStream = new DeflateStream(destination, compressionLevel, true);
        await source.CopyToAsync(deflateStream, cancellationToken);
        await deflateStream.FlushAsync(cancellationToken);
    }

    /// <summary>
    ///     <para xml:lang="en">Decompress from source stream to destination stream (async)</para>
    ///     <para xml:lang="zh">从源流解压到目标流(异步)</para>
    /// </summary>
    public static ValueTask DecompressAsync(Stream source, Stream destination, CancellationToken cancellationToken = default) => DecompressAsync(source, destination, long.MaxValue, cancellationToken);

    /// <summary>
    ///     <para xml:lang="en">Decompress from source stream to destination stream with a size limit (async, zip-bomb protection)</para>
    ///     <para xml:lang="zh">限制解压后大小地从源流解压到目标流(异步,防压缩炸弹)</para>
    /// </summary>
    /// <param name="source">
    ///     <para xml:lang="en">Compressed source stream</para>
    ///     <para xml:lang="zh">压缩的源流</para>
    /// </param>
    /// <param name="destination">
    ///     <para xml:lang="en">Destination stream</para>
    ///     <para xml:lang="zh">目标流</para>
    /// </param>
    /// <param name="maxDecompressedBytes">
    ///     <para xml:lang="en">Maximum decompressed size in bytes; exceeding it throws <see cref="InvalidDataException" /></para>
    ///     <para xml:lang="zh">解压后的最大字节数,超过时抛出 <see cref="InvalidDataException" /></para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">Cancellation token</para>
    ///     <para xml:lang="zh">取消令牌</para>
    /// </param>
    public static async ValueTask DecompressAsync(Stream source, Stream destination, long maxDecompressedBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecompressedBytes);
        await using var deflateStream = new DeflateStream(source, CompressionMode.Decompress, true);
        await new ExtractionBudget(maxDecompressedBytes).CopyAsync(deflateStream, destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     <para xml:lang="en">Compress many payloads concurrently</para>
    ///     <para xml:lang="zh">并行压缩多个字节数组</para>
    /// </summary>
    public static async Task<IReadOnlyList<byte[]>> CompressManyAsync(IEnumerable<byte[]> payloads, CompressionLevel compressionLevel = CompressionLevel.Optimal, int degreeOfParallelism = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payloads);
        var list = payloads as IList<byte[]> ?? [.. payloads];
        if (list.Count == 0)
        {
            return [];
        }
        var results = new byte[list.Count][];
        var dop = degreeOfParallelism <= 0 ? Environment.ProcessorCount : degreeOfParallelism;
        await Parallel.ForEachAsync(Enumerable.Range(0, list.Count), new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = cancellationToken }, async (i, ct) =>
        {
            var data = list[i];
            results[i] = await CompressAsync(data, compressionLevel, ct).ConfigureAwait(false);
        });
        return results;
    }

    /// <summary>
    ///     <para xml:lang="en">Decompress many payloads concurrently</para>
    ///     <para xml:lang="zh">并行解压多个字节数组</para>
    /// </summary>
    public static async Task<IReadOnlyList<byte[]>> DecompressManyAsync(IEnumerable<byte[]> payloads, int degreeOfParallelism = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payloads);
        var list = payloads as IList<byte[]> ?? [.. payloads];
        if (list.Count == 0)
        {
            return [];
        }
        var results = new byte[list.Count][];
        var dop = degreeOfParallelism <= 0 ? Environment.ProcessorCount : degreeOfParallelism;
        await Parallel.ForEachAsync(Enumerable.Range(0, list.Count), new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = cancellationToken }, async (i, ct) =>
        {
            var data = list[i];
            results[i] = await DecompressAsync(data, ct).ConfigureAwait(false);
        });
        return results;
    }

    /// <summary>
    ///     <para xml:lang="en">Compress many stream jobs concurrently</para>
    ///     <para xml:lang="zh">并行压缩多个流任务</para>
    /// </summary>
    public static async Task CompressManyAsync(IEnumerable<(Stream source, Stream destination)> jobs, CompressionLevel compressionLevel = CompressionLevel.Optimal, int degreeOfParallelism = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var list = jobs as IList<(Stream source, Stream destination)> ?? [.. jobs];
        if (list.Count == 0)
        {
            return;
        }
        var dop = degreeOfParallelism <= 0 ? Environment.ProcessorCount : degreeOfParallelism;
        await Parallel.ForEachAsync(Enumerable.Range(0, list.Count), new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = cancellationToken }, async (i, ct) =>
        {
            var (source, destination) = list[i];
            await CompressAsync(source, destination, compressionLevel, ct).ConfigureAwait(false);
        });
    }

    /// <summary>
    ///     <para xml:lang="en">Decompress many stream jobs concurrently</para>
    ///     <para xml:lang="zh">并行解压多个流任务</para>
    /// </summary>
    public static async Task DecompressManyAsync(IEnumerable<(Stream source, Stream destination)> jobs, int degreeOfParallelism = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var list = jobs as IList<(Stream source, Stream destination)> ?? [.. jobs];
        if (list.Count == 0)
        {
            return;
        }
        var dop = degreeOfParallelism <= 0 ? Environment.ProcessorCount : degreeOfParallelism;
        await Parallel.ForEachAsync(Enumerable.Range(0, list.Count), new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = cancellationToken }, async (i, ct) =>
        {
            var (source, destination) = list[i];
            await DecompressAsync(source, destination, ct).ConfigureAwait(false);
        });
    }
}