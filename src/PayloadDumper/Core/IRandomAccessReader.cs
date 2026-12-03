using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Random-access byte source shared by local files, ZIP slices and HTTP range readers.
/// Kept in its own file so focused tests can compile the ZIP reader without pulling in
/// payload extraction or network implementations.
/// </summary>
public interface IRandomAccessReader : IAsyncDisposable
{
    ValueTask<long> GetSizeAsync(CancellationToken cancellationToken);
    ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken);
    long BytesRead { get; }
}

public static class RandomAccessReaderExtensions
{
    public static async ValueTask<byte[]> ReadExactlyAsync(
        this IRandomAccessReader reader,
        long offset,
        int size,
        CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            int readTotal = 0;
            while (readTotal < size)
            {
                int read = await reader
                    .ReadAsync(offset + readTotal, buffer.AsMemory(readTotal, size - readTotal), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException($"无法读取足够数据: 期望 {size} 实际 {readTotal}");
                }
                readTotal += read;
            }

            var result = new byte[size];
            Buffer.BlockCopy(buffer, 0, result, 0, size);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
