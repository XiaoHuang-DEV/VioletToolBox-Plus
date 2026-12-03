using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using SharpCompress.Compressors.BZip2;

namespace Payload_Dumper_C_.Core;

public static class BsDiff
{
    private static readonly byte[] BsDiffMagic = "BSDIFF40"u8.ToArray();
    private static readonly byte[] Bsdf2Magic5 = "BSDF2"u8.ToArray();

    public static byte[] ApplyBsdf2Patch(ReadOnlySpan<byte> oldData, ReadOnlySpan<byte> patchData)
    {
        using var patchStream = new MemoryStream(patchData.ToArray(), writable: false);

        Span<byte> magic = stackalloc byte[8];
        if (patchStream.Read(magic) != 8) throw new InvalidDataException("patch 头不足");

        byte algControl;
        byte algDiff;
        byte algExtra;

        if (magic.SequenceEqual(BsDiffMagic))
        {
            algControl = 1;
            algDiff = 1;
            algExtra = 1;
        }
        else if (magic.Slice(0, 5).SequenceEqual(Bsdf2Magic5))
        {
            algControl = magic[5];
            algDiff = magic[6];
            algExtra = magic[7];
        }
        else
        {
            throw new InvalidDataException("patch magic 不正确");
        }

        long lenControl = DecodeInt64(ReadExactly(patchStream, 8));
        long lenDiff = DecodeInt64(ReadExactly(patchStream, 8));
        long lenNew = DecodeInt64(ReadExactly(patchStream, 8));

        if (lenControl < 0 || lenControl > int.MaxValue) throw new InvalidDataException("patch control 长度无效");
        if (lenDiff < 0 || lenDiff > int.MaxValue) throw new InvalidDataException("patch diff 长度无效");
        if (lenNew < 0 || lenNew > int.MaxValue) throw new InvalidDataException("patch new 长度无效");

        byte[] controlCompressed = ReadExactly(patchStream, (int)lenControl);
        byte[] diffCompressed = ReadExactly(patchStream, (int)lenDiff);
        byte[] extraCompressed = ReadToEnd(patchStream);

        long controlLimit;
        try
        {
            controlLimit = checked(lenNew * 24 + 24);
        }
        catch (OverflowException)
        {
            controlLimit = int.MaxValue;
        }

        if (controlLimit > int.MaxValue) controlLimit = int.MaxValue;

        byte[] control = Decompress(algControl, controlCompressed, controlLimit);
        byte[] diff = Decompress(algDiff, diffCompressed, lenNew);
        byte[] extra = Decompress(algExtra, extraCompressed, lenNew);

        var newData = new byte[checked((int)lenNew)];
        int controlPos = 0;
        int diffPos = 0;
        int extraPos = 0;
        int newPos = 0;
        int oldPos = 0;

        while (controlPos < control.Length)
        {
            if (controlPos + 24 > control.Length) throw new InvalidDataException("control block 不完整");

            long x = DecodeInt64(control.AsSpan(controlPos, 8));
            long y = DecodeInt64(control.AsSpan(controlPos + 8, 8));
            long z = DecodeInt64(control.AsSpan(controlPos + 16, 8));
            controlPos += 24;

            if (x < 0 || y < 0 || z < 0) throw new InvalidDataException("control tuple 无效");
            if (x > int.MaxValue || y > int.MaxValue) throw new InvalidDataException("control tuple 长度溢出");
            if (newPos + x > newData.Length) throw new InvalidDataException("new 数据越界(x)");
            if (diffPos + x > diff.Length) throw new InvalidDataException("diff 数据越界");

            for (int i = 0; i < x; i++)
            {
                int oldIndex = oldPos + i;
                if ((uint)oldIndex >= (uint)oldData.Length)
                {
                    throw new InvalidDataException($"old 数据越界: {oldIndex}/{oldData.Length}");
                }

                sbyte diffByte = unchecked((sbyte)diff[diffPos + i]);
                newData[newPos + i] = unchecked((byte)(oldData[oldIndex] + diffByte));
            }

            newPos += (int)x;
            oldPos = checked(oldPos + (int)x);
            diffPos += (int)x;

            if (newPos + y > newData.Length) throw new InvalidDataException("new 数据越界(y)");
            if (extraPos + y > extra.Length) throw new InvalidDataException("extra 数据越界");

            extra.AsSpan(extraPos, (int)y).CopyTo(newData.AsSpan(newPos, (int)y));
            newPos += (int)y;
            extraPos += (int)y;

            long nextOldPos = oldPos + z;
            if (nextOldPos < 0 || nextOldPos > oldData.Length)
            {
                throw new InvalidDataException($"old 位置越界: {nextOldPos}/{oldData.Length}");
            }

            oldPos = (int)nextOldPos;
        }

        if (newPos != newData.Length)
        {
            throw new InvalidDataException($"patch 输出长度不符: {newPos}/{newData.Length}");
        }

        return newData;
    }

    private static byte[] Decompress(byte alg, byte[] data, long maxOutputBytes)
    {
        return alg switch
        {
            0 => data,
            1 => DecompressBZip2(data, maxOutputBytes),
            2 => DecompressBrotli(data, maxOutputBytes),
            _ => throw new InvalidDataException($"未知 BSDF2 算法: {alg}"),
        };
    }

    private static byte[] DecompressBZip2(byte[] data, long maxOutputBytes)
    {
        using var input = new MemoryStream(data, writable: false);
        using var bz = BZip2Stream.Create(input, SharpCompress.Compressors.CompressionMode.Decompress, false, false, false);
        return CopyBounded(bz, maxOutputBytes);
    }

    private static byte[] DecompressBrotli(byte[] data, long maxOutputBytes)
    {
        using var input = new MemoryStream(data, writable: false);
        using var br = new BrotliStream(input, CompressionMode.Decompress, leaveOpen: false);
        return CopyBounded(br, maxOutputBytes);
    }

    private static byte[] CopyBounded(Stream source, long maxOutputBytes)
    {
        if (maxOutputBytes <= 0 || maxOutputBytes > int.MaxValue)
        {
            throw new InvalidDataException("解压输出上限无效");
        }

        using var output = new MemoryStream();
        var buffer = new byte[1 << 20];
        long total = 0;
        while (true)
        {
            int read = source.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            total += read;
            if (total > maxOutputBytes)
            {
                throw new InvalidDataException($"解压输出超过上限 {maxOutputBytes} 字节");
            }
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static long DecodeInt64(ReadOnlySpan<byte> data)
    {
        if (data.Length != 8) throw new ArgumentException("需要 8 字节", nameof(data));

        ulong y = BinaryPrimitives.ReadUInt64LittleEndian(data);
        bool neg = (y & (1UL << 63)) != 0;
        y &= ~(1UL << 63);
        long x = unchecked((long)y);
        return neg ? -x : x;
    }

    private static byte[] ReadExactly(Stream s, int count)
    {
        var buf = new byte[count];
        int readTotal = 0;
        while (readTotal < count)
        {
            int r = s.Read(buf, readTotal, count - readTotal);
            if (r == 0) throw new EndOfStreamException();
            readTotal += r;
        }
        return buf;
    }

    private static byte[] ReadToEnd(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
