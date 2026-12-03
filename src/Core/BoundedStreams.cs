using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Core;

/// <summary>
/// Bounded read helpers for untrusted or remote streams. A payload that exceeds the
/// configured cap throws <see cref="InvalidOperationException"/> instead of being
/// buffered unbounded. The class keeps no WPF or UI dependency so it can be exercised
/// directly from the test assembly.
/// </summary>
public static class BoundedStreams
{
    /// <summary>Default response-body cap: 4 MiB.</summary>
    public const long DefaultMaxBytes = 4L * 1024 * 1024;

    /// <summary>
    /// Drain <paramref name="stream"/> into a byte array while enforcing a byte cap.
    /// An externally declared length (for example an HTTP Content-Length header) is
    /// checked before any byte is read; seekable streams without a declared length are
    /// checked against their reported <see cref="Stream.Length"/> upfront. When neither
    /// source is available, the cumulative read total is enforced while draining.
    /// </summary>
    /// <param name="stream">Source stream to read.</param>
    /// <param name="maxBytes">Maximum accepted body size in bytes.</param>
    /// <param name="declaredLength">Length reported by the protocol, if available.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The fully buffered body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> is non-positive.</exception>
    /// <exception cref="InvalidOperationException">The body exceeds <paramref name="maxBytes"/>.</exception>
    public static async Task<byte[]> ReadBoundedAsync(
        Stream stream,
        long maxBytes = DefaultMaxBytes,
        long? declaredLength = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        long? upfrontLength = declaredLength ?? (stream.CanSeek ? stream.Length : null);
        if (upfrontLength is long declared && declared > maxBytes)
        {
            throw new InvalidOperationException(
                $"Response body exceeds the {maxBytes}-byte limit: declared length {declared} bytes.");
        }

        await using var output = new MemoryStream();
        var buffer = new byte[81_920];
        long total = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);
            if (read <= 0) break;

            if (total + read > maxBytes)
            {
                throw new InvalidOperationException(
                    $"Response body exceeds the {maxBytes}-byte limit: received at least {total + read} bytes.");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);
            total += read;
        }

        return output.ToArray();
    }
}
