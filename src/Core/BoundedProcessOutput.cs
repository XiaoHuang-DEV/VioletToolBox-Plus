using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Core;

/// <summary>
/// Drain process output without allowing an unbounded StringBuilder to exhaust memory.
/// Output beyond the cap is discarded, not buffered, so a runaway child process cannot
/// grow the host process while it is being killed or timed out.
/// </summary>
internal static class BoundedProcessOutput
{
    internal const int DefaultMaxChars = 4 * 1024 * 1024;

    public static async Task<string> ReadAsync(
        StreamReader reader,
        int maxChars = DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChars);

        var builder = new StringBuilder(Math.Min(maxChars, 64 * 1024));
        var buffer = new char[8192];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0) break;
            if (builder.Length >= maxChars) continue;

            int remaining = maxChars - builder.Length;
            builder.Append(buffer, 0, Math.Min(read, remaining));
        }

        return builder.ToString();
    }
}
