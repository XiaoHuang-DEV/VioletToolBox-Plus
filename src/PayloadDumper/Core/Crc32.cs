namespace Payload_Dumper_C_.Core;

/// <summary>
/// CRC-32 checksum using the IEEE 802.3 reflected polynomial (0xEDB88320),
/// matching the checksum stored in ZIP central directory entries.
/// </summary>
public static class Crc32
{
    /// <summary>Reserved initial CRC value used to start a running checksum.</summary>
    public const uint Initial = 0xFFFFFFFF;
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }

            table[i] = crc;
        }

        return table;
    }

    /// <summary>Returns the final ZIP CRC-32 value for the supplied data.</summary>
    public static uint Compute(ReadOnlySpan<byte> data) => Finish(Update(Initial, data));

    /// <summary>Continues a running CRC over another chunk of data.</summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    /// <summary>Applies the final XOR to a running CRC value.</summary>
    public static uint Finish(uint crc) => crc ^ Initial;
}
