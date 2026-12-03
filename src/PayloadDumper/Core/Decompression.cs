using System.IO;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using ZstdSharp;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Creates decompressor streams over an already bounded source stream. Output
/// size enforcement lives in the caller's stream-to-extents writer so operation
/// data never has to be buffered as a whole byte array.
/// </summary>
public static class Decompression
{
    public static Stream CreateBZip2(Stream source) =>
        BZip2Stream.Create(source, SharpCompress.Compressors.CompressionMode.Decompress, false, false, false);

    public static Stream CreateXz(Stream source) => new XZStream(source);

    public static Stream CreateZstd(Stream source) => new DecompressionStream(source);
}
