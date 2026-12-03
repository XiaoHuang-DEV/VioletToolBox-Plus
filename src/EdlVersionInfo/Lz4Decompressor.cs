namespace Yu.Modular.Qualcomm.Firehose.Parsers;

/// <summary>
/// Minimal LZ4 block decompressor - supports only the LZ4 block format (not frame format)
/// Used to decompress erofs compressed data blocks
/// </summary>
public static class Lz4Decompressor
{
    /// <summary>
    /// Decompress LZ4 block data
    /// </summary>
    /// <param name="src">Compressed data</param>
    /// <param name="srcOffset">Source offset</param>
    /// <param name="srcLength">Compressed data length</param>
    /// <param name="dst">Output buffer (must be pre-allocated)</param>
    /// <param name="dstOffset">Destination offset</param>
    /// <param name="dstLength">Expected decompressed size</param>
    /// <returns>Actual decompressed byte count; -1 means failure</returns>
    public static int Decompress(byte[] src, int srcOffset, int srcLength,
        byte[] dst, int dstOffset, int dstLength)
    {
        var sIdx = srcOffset;
        var sEnd = srcOffset + srcLength;
        var dIdx = dstOffset;
        var dEnd = dstOffset + dstLength;

        while (sIdx < sEnd && dIdx < dEnd)
        {
            // Token byte
            var token = src[sIdx++];
            var literalLen = (token >> 4) & 0x0F;
            var matchLen = token & 0x0F;

            // Extend the literal length
            if (literalLen == 15)
            {
                while (sIdx < sEnd)
                {
                    var b = src[sIdx++];
                    if (b > int.MaxValue - literalLen) return -1;
                    literalLen += b;
                    if (b != 255) break;
                }
            }

            // Copy literal data
            if (literalLen > 0)
            {
                if (sIdx + literalLen > sEnd || dIdx + literalLen > dEnd)
                    return dIdx - dstOffset; // Partial decompression
                Buffer.BlockCopy(src, sIdx, dst, dIdx, literalLen);
                sIdx += literalLen;
                dIdx += literalLen;
            }

            // Check whether the end is reached (the last sequence may have no match)
            if (sIdx >= sEnd) break;

            // Match offset (2 bytes, little-endian)
            if (sIdx + 2 > sEnd) break;
            var offset = src[sIdx] | (src[sIdx + 1] << 8);
            sIdx += 2;
            if (offset == 0) return -1; // Invalid offset

            // Extend the match length (minimum match = 4)
            matchLen += 4;
            if (matchLen == 19) // 15 + 4
            {
                while (sIdx < sEnd)
                {
                    var b = src[sIdx++];
                    if (b > int.MaxValue - matchLen) return -1;
                    matchLen += b;
                    if (b != 255) break;
                }
            }

            // Copy match data (may overlap the destination)
            var matchSrc = dIdx - offset;
            if (matchSrc < dstOffset) return -1;

            var toCopy = Math.Min(matchLen, dEnd - dIdx);
            for (var i = 0; i < toCopy; i++)
                dst[dIdx + i] = dst[matchSrc + i];
            dIdx += toCopy;
        }

        return dIdx - dstOffset;
    }
}
